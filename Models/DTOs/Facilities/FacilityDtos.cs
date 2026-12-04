using System.ComponentModel.DataAnnotations;

namespace DailyGourmet.Api.Models.DTOs.Facilities;

public class FacilityDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CustomerNumber { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string ContactPerson { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public Guid LocationId { get; set; }
    public string LocationName { get; set; } = string.Empty;
    public string ActiveWeekdays { get; set; } = string.Empty;
    public TimeSpan? DeliveryWindowStart { get; set; }
    public TimeSpan? DeliveryWindowEnd { get; set; }
    public int? DeliveryDurationMinutes { get; set; }
    public string? DeliveryRequirements { get; set; }
    public decimal PortionPrice { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string? RouteNumber { get; set; }
    /// <summary>Facility may reduce portions on the delivery day until the Tagesanpassung cutoff.</summary>
    public bool SameDayAdjustmentEnabled { get; set; }
    /// <summary>True only on the response to a Create/Update/Invite call that actually issued a
    /// FACILITY_ADMIN invite for this facility's Email — lets the frontend show the link dialog.</summary>
    public bool AdminInvited { get; set; }
    /// <summary>Set alongside AdminInvited — the auto-generated login username and "set your
    /// password" link, to copy and share manually (see InviteLinkDto).</summary>
    public string? AdminUsername { get; set; }
    public string? AdminInviteLink { get; set; }
    /// <summary>Status of the facility's FACILITY_ADMIN login: null = none yet, EINGELADEN = invite
    /// pending, AKTIV = password set.</summary>
    public string? AdminLoginStatus { get; set; }
}

public class CreateFacilityDto
{
    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [Required, MaxLength(300)]
    public string Address { get; set; } = string.Empty;

    // Contact fields are optional. An email, when given, is validated in FacilityHandler and used to
    // invite the facility's FACILITY_ADMIN login (on create, and on edit while no login exists yet).
    [MaxLength(200)]
    public string? ContactPerson { get; set; }

    [MaxLength(256)]
    public string? Email { get; set; }

    [MaxLength(50)]
    public string? Phone { get; set; }

    [Required]
    public Guid LocationId { get; set; }

    public string ActiveWeekdays { get; set; } = "Mo,Di,Mi,Do,Fr";

    public TimeSpan? DeliveryWindowStart { get; set; }
    public TimeSpan? DeliveryWindowEnd { get; set; }

    [Range(1, 480)]
    public int? DeliveryDurationMinutes { get; set; }

    [MaxLength(1000)]
    public string? DeliveryRequirements { get; set; }

    [Range(0, 1000)]
    public decimal PortionPrice { get; set; }

    [MaxLength(1000)]
    public string? Notes { get; set; }

    [MaxLength(20)]
    public string? RouteNumber { get; set; }

    /// <summary>Contractual agreement: facility may reduce portions on the delivery day.</summary>
    public bool SameDayAdjustmentEnabled { get; set; }
}

public class UpdateFacilityDto : CreateFacilityDto
{
    [Required]
    public string Status { get; set; } = "AKTIV";
}

public class FacilityClosureDto
{
    public Guid Id { get; set; }
    public Guid FacilityId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string? Note { get; set; }
    public bool AddedByAdmin { get; set; }
}

public class SaveFacilityClosureDto
{
    [Required] public DateOnly StartDate { get; set; }
    [Required] public DateOnly EndDate { get; set; }
    [MaxLength(500)] public string? Note { get; set; }
}

/// <summary>Portal-Selbstbedienung: bewusst nur Kontaktdaten — Preise, Tour, Standort und Status
/// bleiben Verwaltungssache und sind hier nicht änderbar.</summary>
public class UpdatePortalFacilityDto
{
    [Required, MaxLength(300)]
    public string Address { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? ContactPerson { get; set; }

    [MaxLength(256)]
    public string? Email { get; set; }

    [MaxLength(50)]
    public string? Phone { get; set; }
}

/// <summary>Preview of what a hard Facility delete would take with it — shown in the confirmation
/// dialog before DeleteAsync actually runs.</summary>
public class FacilityDeleteImpactDto
{
    public int OrderCount { get; set; }
    public int ClosureCount { get; set; }
    public int UserCount { get; set; }
    public int RouteStopCount { get; set; }
}
