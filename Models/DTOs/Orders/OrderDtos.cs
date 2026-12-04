using System.ComponentModel.DataAnnotations;

namespace DailyGourmet.Api.Models.DTOs.Orders;

public class OrderItemDto
{
    public Guid Id { get; set; }
    public DateOnly Date { get; set; }
    public Guid RecipeId { get; set; }
    public string RecipeName { get; set; } = string.Empty;
    /// <summary>Billable quantity (after any same-day reduction).</summary>
    public int Portions { get; set; }
    /// <summary>Originally ordered quantity — only set once the item was reduced on the delivery day.</summary>
    public int? OriginalPortions { get; set; }
    public DateTime? SameDayAdjustedAtUtc { get; set; }
    public string? Note { get; set; }
}

public class OrderDto
{
    public Guid Id { get; set; }
    public Guid FacilityId { get; set; }
    public string FacilityName { get; set; } = string.Empty;
    public Guid MealPlanId { get; set; }
    public int CalendarWeek { get; set; }
    public int Year { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime? SubmittedAt { get; set; }
    /// <summary>Facility changed the order after submitting; cleared when the kitchen confirms/edits.</summary>
    public DateTime? ChangedAfterSubmitAt { get; set; }
    public DateTime DeadlineAtUtc { get; set; }
    /// <summary>Whether the facility has a same-day reduction agreement (Facility.SameDayAdjustmentEnabled).</summary>
    public bool SameDayAdjustmentEnabled { get; set; }
    /// <summary>Local cutoff time on the delivery day (facility override or tenant default).</summary>
    public TimeSpan SameDayAdjustmentDeadlineTime { get; set; }
    public List<OrderItemDto> Items { get; set; } = [];
}

public class SaveOrderItemDto
{
    [Required] public DateOnly Date { get; set; }
    [Required] public Guid RecipeId { get; set; }
    [Range(0, int.MaxValue)] public int Portions { get; set; }
    public string? Note { get; set; }
}

public class SaveOrderDto
{
    public Guid? FacilityId { get; set; }
    [Required] public Guid MealPlanId { get; set; }
    public List<SaveOrderItemDto> Items { get; set; } = [];
    public bool Submit { get; set; }
}

public class OverrideOrderDto
{
    [Required, MinLength(1)] public string Reason { get; set; } = string.Empty;
}

/// <summary>One line of a same-day adjustment — always a reduction (or unchanged) on an item that
/// already exists on the order, never a new item and never an increase. See
/// OrderHandler.AdjustSameDayAsync.</summary>
public class AdjustOrderItemDto
{
    [Required] public Guid ItemId { get; set; }
    [Range(0, int.MaxValue)] public int Portions { get; set; }
    [Required, MinLength(1)] public string Note { get; set; } = string.Empty;
}

public class AdjustOrderDto
{
    [Required, MinLength(1)] public List<AdjustOrderItemDto> Items { get; set; } = [];
}

public class AuditLogEntryDto
{
    public Guid Id { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string UserName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}
