using DailyGourmet.Api.Authentication;
using DailyGourmet.Api.Data;
using DailyGourmet.Api.Helpers;
using DailyGourmet.Api.Models.DTOs;
using DailyGourmet.Api.Models.DTOs.Facilities;
using DailyGourmet.Api.Models.Entities;
using DailyGourmet.Api.Models.Enums;
using DailyGourmet.Api.Options;
using DailyGourmet.Api.Repositories.Interfaces;
using DailyGourmet.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DailyGourmet.Api.Handlers;

public class FacilityHandler(
    IRepository<Facility> facilities,
    IRepository<Location> locations,
    ITenantSettingsRepository tenantSettings,
    ITenantContext tenantContext,
    DailyGourmetDbContext db,
    IEmailService email,
    IOptions<AppOptions> appOptions,
    IFeatureFlagService featureFlags)
{
    public async Task<PagedResult<FacilityDto>> ListAsync(string? search, Guid? locationId, Guid? tenantId, int page, int pageSize, CancellationToken ct = default)
    {
        // tenantId is only ever passed by the super-admin route (SuperAdminController) — a normal
        // tenant caller already gets this for free via the EF tenant query filter and passes null.
        var query = tenantId is { } tid ? facilities.Query().IgnoreQueryFilters().Where(f => f.TenantId == tid) : facilities.Query();
        query = query.Include(f => f.Location);

        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(f => f.Name.Contains(search) || f.ContactPerson.Contains(search));
        if (locationId is { } lid)
            query = query.Where(f => f.LocationId == lid);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(f => f.Name)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(f => ToDto(f))
            .ToListAsync(ct);

        var ids = items.Select(i => i.Id).ToList();
        var logins = await db.Users.IgnoreQueryFilters()
            .Where(u => u.FacilityId != null && ids.Contains(u.FacilityId.Value) && u.Role == Role.FACILITY_ADMIN && u.Status != UserStatus.DEAKTIVIERT)
            .Select(u => new { FacilityId = u.FacilityId!.Value, u.Status })
            .ToListAsync(ct);
        foreach (var item in items)
        {
            var statuses = logins.Where(l => l.FacilityId == item.Id).Select(l => l.Status).ToList();
            item.AdminLoginStatus = statuses.Count == 0 ? null
                : statuses.Contains(UserStatus.AKTIV) ? nameof(UserStatus.AKTIV) : nameof(UserStatus.EINGELADEN);
        }

        return new PagedResult<FacilityDto> { Items = items, Total = total, Page = page, PageSize = pageSize };
    }

    public async Task<FacilityDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var facility = await facilities.Query().Include(f => f.Location).FirstOrDefaultAsync(f => f.Id == id, ct)
            ?? throw new NotFoundException(nameof(Facility), id);
        if (tenantContext.FacilityId is { } own && own != id)
            throw new ForbiddenException("Kein Zugriff auf eine andere Einrichtung.");
        return ToDto(facility);
    }

    public async Task<FacilityDto> CreateAsync(Guid tenantId, CreateFacilityDto dto, CancellationToken ct = default)
    {
        if (await locations.GetByIdAsync(dto.LocationId, ct) is null)
            throw new ValidationException("Der ausgewählte Standort existiert nicht.");

        var email = NormalizeEmail(dto.Email);
        var autoInviteEnabled = email.Length > 0 && await featureFlags.IsEnabledAsync(tenantId, "facility-auto-invite", ct);

        var settings = await tenantSettings.GetAsync(tenantId, ct);
        var prefix = settings?.FacilityNumberPrefix ?? "DG-1";
        var customerNumber = await NextCustomerNumberAsync(tenantId, prefix, ct);

        var facility = new Facility
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LocationId = dto.LocationId,
            Name = dto.Name.Trim(),
            CustomerNumber = customerNumber,
            Address = dto.Address.Trim(),
            ContactPerson = dto.ContactPerson?.Trim() ?? string.Empty,
            Email = email,
            Phone = dto.Phone?.Trim() ?? string.Empty,
            ActiveWeekdays = dto.ActiveWeekdays,
            DeliveryWindowStart = dto.DeliveryWindowStart,
            DeliveryWindowEnd = dto.DeliveryWindowEnd,
            DeliveryDurationMinutes = dto.DeliveryDurationMinutes,
            DeliveryRequirements = dto.DeliveryRequirements,
            PortionPrice = dto.PortionPrice,
            Status = FacilityStatus.AKTIV,
            Notes = dto.Notes,
            RouteNumber = dto.RouteNumber,
            SameDayAdjustmentEnabled = dto.SameDayAdjustmentEnabled,
        };

        // Facility + its invited admin in one transaction: previously the facility was committed
        // first, so a failing user insert surfaced as an error while the facility already existed —
        // and the user's "retry" then created a duplicate.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await facilities.AddAsync(facility, ct);
        await facilities.SaveChangesAsync(ct);

        User? invitedAdmin = null;
        // The facility's Email doubles as the login for its FACILITY_ADMIN — auto-invite one now,
        // the same way UserManagementHandler.InviteAsync invites any other user. Gated by the
        // facility-auto-invite flag so a tenant can opt out without a code change.
        if (autoInviteEnabled)
        {
            var username = await UserInvitationHelper.GenerateUniqueUsernameAsync(db, email, ct);
            invitedAdmin = UserInvitationHelper.BuildInvitedUser(tenantId, facility.Id, AdminDisplayName(facility), username, email, Role.FACILITY_ADMIN);
            db.Users.Add(invitedAdmin);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);

        facility.Location = (await locations.GetByIdAsync(dto.LocationId, ct))!;
        var result = ToDto(facility);

        if (invitedAdmin is not null)
            await SendInviteAndFillResultAsync(invitedAdmin, result);
        result.AdminLoginStatus = invitedAdmin?.Status.ToString();

        return result;
    }

    /// <summary>Empty/whitespace → "" (the column stays NOT NULL; most imported facilities have no
    /// contact data). A non-empty value must be a valid address because it becomes a login invite.</summary>
    private static string NormalizeEmail(string? raw)
    {
        var email = raw?.Trim() ?? string.Empty;
        if (email.Length > 0 && !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email))
            throw new ValidationException("Bitte eine gültige E-Mail-Adresse eingeben oder das Feld leer lassen.");
        return email;
    }

    private static string AdminDisplayName(Facility facility) =>
        string.IsNullOrWhiteSpace(facility.ContactPerson) ? facility.Name : facility.ContactPerson;

    private async Task SendInviteAndFillResultAsync(User invitedAdmin, FacilityDto result)
    {
        await SendFacilityInviteEmailAsync(invitedAdmin);
        result.AdminInvited = true;
        result.AdminUsername = invitedAdmin.Username;
        result.AdminInviteLink = UserInvitationHelper.BuildAcceptInviteUrl(appOptions.Value.PublicBaseUrl, invitedAdmin.InvitationToken!);
    }

    private Task<User?> FindFacilityAdminAsync(Guid facilityId, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters()
            .Where(u => u.FacilityId == facilityId && u.Role == Role.FACILITY_ADMIN && u.Status != UserStatus.DEAKTIVIERT)
            .OrderBy(u => u.CreatedAt)
            .FirstOrDefaultAsync(ct);

    /// <summary>Creates the facility's FACILITY_ADMIN invite if none exists yet, or re-issues the
    /// token (with the facility's current email) for one that hasn't accepted yet. Returns null when
    /// nothing was sent: no email, or the login is already active.</summary>
    private async Task<User?> IssueFacilityAdminInviteAsync(Facility facility, bool force, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(facility.Email)) return null;

        var admin = await FindFacilityAdminAsync(facility.Id, ct);
        if (admin is null)
        {
            var username = await UserInvitationHelper.GenerateUniqueUsernameAsync(db, facility.Email, ct);
            admin = UserInvitationHelper.BuildInvitedUser(facility.TenantId, facility.Id, AdminDisplayName(facility), username, facility.Email, Role.FACILITY_ADMIN);
            db.Users.Add(admin);
            await db.SaveChangesAsync(ct);
            return admin;
        }

        if (admin.Status != UserStatus.EINGELADEN) return null;
        var emailChanged = !string.Equals(admin.Email, facility.Email, StringComparison.OrdinalIgnoreCase);
        if (!force && !emailChanged) return null;

        admin.Email = facility.Email;
        admin.InvitationToken = Guid.NewGuid().ToString("N");
        admin.InvitationExpiresAt = DateTime.UtcNow.AddHours(72);
        admin.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return admin;
    }

    /// <summary>Explicit "Einladung senden" from the facility list: (re)sends the invite to the
    /// facility's email and returns the link to share manually. Not gated by facility-auto-invite,
    /// since an admin clicking the button is an explicit decision.</summary>
    public async Task<FacilityDto> SendAdminInviteAsync(Guid id, CancellationToken ct = default)
    {
        var facility = await facilities.Query().Include(f => f.Location).FirstOrDefaultAsync(f => f.Id == id, ct)
            ?? throw new NotFoundException(nameof(Facility), id);
        if (string.IsNullOrWhiteSpace(facility.Email))
            throw new ValidationException("Für diese Einrichtung ist keine E-Mail-Adresse hinterlegt.");

        var existing = await FindFacilityAdminAsync(facility.Id, ct);
        if (existing is { Status: UserStatus.AKTIV })
            throw new ConflictException($"Die Einrichtung hat bereits einen aktiven Zugang (Benutzername „{existing.Username}“). Ein neues Passwort kann über die Benutzerverwaltung zurückgesetzt werden.");

        var admin = await IssueFacilityAdminInviteAsync(facility, force: true, ct)
            ?? throw new ConflictException("Einladung konnte nicht erstellt werden.");
        var result = ToDto(facility);
        await SendInviteAndFillResultAsync(admin, result);
        result.AdminLoginStatus = admin.Status.ToString();
        return result;
    }

    /// <summary>Next free "{prefix}{seq:000}" for this tenant. Deliberately max-suffix + 1 rather than
    /// count + 1: facilities are hard-deleted (see DeleteAsync), so after a delete count + 1 lands on a
    /// number that's still taken and the (TenantId, CustomerNumber) unique index throws a 500.
    /// Explicit TenantId filter + IgnoreQueryFilters so a super-admin caller doesn't see other tenants'.</summary>
    private async Task<string> NextCustomerNumberAsync(Guid tenantId, string prefix, CancellationToken ct)
    {
        var existing = await facilities.Query().IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId)
            .Select(f => f.CustomerNumber)
            .ToListAsync(ct);
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var maxSequence = existing
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(n => int.TryParse(n[prefix.Length..], out var seq) ? seq : 0)
            .DefaultIfEmpty(0)
            .Max();

        var next = maxSequence + 1;
        while (taken.Contains($"{prefix}{next:000}")) next++;
        return $"{prefix}{next:000}";
    }

    private async Task SendFacilityInviteEmailAsync(User user)
    {
        var baseUrl = appOptions.Value.PublicBaseUrl.TrimEnd('/');
        var acceptUrl = $"{baseUrl}/accept-invite/{user.InvitationToken}";
        var body = $"""
            <p>Für Ihre Einrichtung wurde ein Zugang zu Daily Gourmet angelegt. Klicken Sie auf den Button unten, um Ihr Passwort festzulegen und sich anzumelden.</p>
            <p>Der Link ist 72 Stunden gültig.</p>
            """;
        var html = EmailTemplate.Render("Ihr Zugang zu Daily Gourmet ist bereit.", body, "Konto aktivieren", acceptUrl);
        var text = $"Für Ihre Einrichtung wurde ein Zugang zu Daily Gourmet angelegt. Passwort festlegen: {acceptUrl}\nDer Link ist 72 Stunden gültig.";
        await email.SendAsync(user.Email, user.Name, "Zugang zu Daily Gourmet", html, text);
    }

    public async Task<FacilityDto> UpdateAsync(Guid id, UpdateFacilityDto dto, CancellationToken ct = default)
    {
        var facility = await facilities.GetByIdAsync(id, ct) ?? throw new NotFoundException(nameof(Facility), id);
        if (await locations.GetByIdAsync(dto.LocationId, ct) is null)
            throw new ValidationException("Der ausgewählte Standort existiert nicht.");
        if (!Enum.TryParse<FacilityStatus>(dto.Status, out var status))
            throw new ValidationException("Ungültiger Status.");

        facility.LocationId = dto.LocationId;
        facility.Name = dto.Name.Trim();
        facility.Address = dto.Address.Trim();
        facility.ContactPerson = dto.ContactPerson?.Trim() ?? string.Empty;
        facility.Email = NormalizeEmail(dto.Email);
        facility.Phone = dto.Phone?.Trim() ?? string.Empty;
        facility.ActiveWeekdays = dto.ActiveWeekdays;
        facility.DeliveryWindowStart = dto.DeliveryWindowStart;
        facility.DeliveryWindowEnd = dto.DeliveryWindowEnd;
        facility.DeliveryDurationMinutes = dto.DeliveryDurationMinutes;
        facility.DeliveryRequirements = dto.DeliveryRequirements;
        facility.PortionPrice = dto.PortionPrice;
        facility.Status = status;
        facility.Notes = dto.Notes;
        facility.RouteNumber = dto.RouteNumber;
        facility.SameDayAdjustmentEnabled = dto.SameDayAdjustmentEnabled;

        facilities.Update(facility);
        await facilities.SaveChangesAsync(ct);

        facility.Location = (await locations.GetByIdAsync(dto.LocationId, ct))!;
        var result = ToDto(facility);

        // Saving an email invites the facility (first time, or new address while the invite is
        // still pending) — same flag as on create.
        if (facility.Email.Length > 0 && await featureFlags.IsEnabledAsync(facility.TenantId, "facility-auto-invite", ct))
        {
            var invited = await IssueFacilityAdminInviteAsync(facility, force: false, ct);
            if (invited is not null) await SendInviteAndFillResultAsync(invited, result);
        }
        result.AdminLoginStatus = (await FindFacilityAdminAsync(facility.Id, ct))?.Status.ToString();
        return result;
    }

    /// <summary>Portal-Selbstbedienung: Einrichtung pflegt ihre eigenen Kontaktdaten — Preise, Tour,
    /// Standort und Status bleiben unangetastet (siehe <see cref="UpdatePortalFacilityDto"/>).</summary>
    public async Task<FacilityDto> UpdateOwnContactAsync(Guid id, UpdatePortalFacilityDto dto, CancellationToken ct = default)
    {
        var facility = await facilities.Query().Include(f => f.Location).FirstOrDefaultAsync(f => f.Id == id, ct)
            ?? throw new NotFoundException(nameof(Facility), id);

        facility.Address = dto.Address.Trim();
        facility.ContactPerson = dto.ContactPerson?.Trim() ?? string.Empty;
        facility.Email = NormalizeEmail(dto.Email);
        facility.Phone = dto.Phone?.Trim() ?? string.Empty;

        facilities.Update(facility);
        await facilities.SaveChangesAsync(ct);

        return ToDto(facility);
    }

    public async Task<FacilityDeleteImpactDto> GetDeleteImpactAsync(Guid id, CancellationToken ct = default)
    {
        if (await facilities.GetByIdAsync(id, ct) is null) throw new NotFoundException(nameof(Facility), id);
        return new FacilityDeleteImpactDto
        {
            OrderCount = await db.Orders.CountAsync(o => o.FacilityId == id, ct),
            ClosureCount = await db.FacilityClosures.CountAsync(c => c.FacilityId == id, ct),
            UserCount = await db.Users.CountAsync(u => u.FacilityId == id, ct),
            RouteStopCount = await db.RouteStops.CountAsync(s => s.FacilityId == id, ct),
        };
    }

    /// <summary>Hard delete, per product decision: cascades through everything referencing this
    /// facility rather than leaving it soft-archived. FK config on Order/RouteStop/MealPlanFacility/
    /// User is deliberately Restrict (see Data/Configurations), so the deletes below are ordered by
    /// hand instead of relying on DB cascade — RouteStops (and their Items) must go before Orders
    /// (and their Items) since RouteStopItem.OrderId/OrderItemId are themselves Restrict. Only the
    /// junction row is removed, not the MealPlan itself — a plan can be shared with other facilities
    /// that should keep it.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var facility = await facilities.GetByIdAsync(id, ct) ?? throw new NotFoundException(nameof(Facility), id);

        var stops = await db.RouteStops.Where(s => s.FacilityId == id).ToListAsync(ct);
        db.RouteStops.RemoveRange(stops);

        var orders = await db.Orders.Where(o => o.FacilityId == id).ToListAsync(ct);
        db.Orders.RemoveRange(orders);

        db.MealPlanFacilities.RemoveRange(db.MealPlanFacilities.Where(m => m.FacilityId == id));
        db.FacilityClosures.RemoveRange(db.FacilityClosures.Where(c => c.FacilityId == id));

        // Deactivate rather than hard-delete: User rows are Restrict-referenced elsewhere
        // (SupportTicket.CreatedByUserId, AuditLog.UserId, etc.) that this facility delete doesn't
        // touch, so hard-deleting could throw on an unrelated FK. Deactivating preserves history.
        var facilityUsers = await db.Users.Where(u => u.FacilityId == id).ToListAsync(ct);
        foreach (var user in facilityUsers)
        {
            user.Status = UserStatus.DEAKTIVIERT;
            user.FacilityId = null;
            user.UpdatedAt = DateTime.UtcNow;
        }

        facilities.Remove(facility);
        await facilities.SaveChangesAsync(ct);
    }

    private static FacilityDto ToDto(Facility f) => new()
    {
        Id = f.Id,
        Name = f.Name,
        CustomerNumber = f.CustomerNumber,
        Address = f.Address,
        ContactPerson = f.ContactPerson,
        Email = f.Email,
        Phone = f.Phone,
        LocationId = f.LocationId,
        LocationName = f.Location?.Name ?? string.Empty,
        ActiveWeekdays = f.ActiveWeekdays,
        DeliveryWindowStart = f.DeliveryWindowStart,
        DeliveryWindowEnd = f.DeliveryWindowEnd,
        DeliveryDurationMinutes = f.DeliveryDurationMinutes,
        DeliveryRequirements = f.DeliveryRequirements,
        PortionPrice = f.PortionPrice,
        Status = f.Status.ToString(),
        Notes = f.Notes,
        RouteNumber = f.RouteNumber,
        SameDayAdjustmentEnabled = f.SameDayAdjustmentEnabled,
    };
}
