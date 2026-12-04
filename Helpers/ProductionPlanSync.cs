using DailyGourmet.Api.Data;
using DailyGourmet.Api.Models.Entities;
using DailyGourmet.Api.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace DailyGourmet.Api.Helpers;

/// <summary>Ordered quantities for production plans. Only orders the kitchen has confirmed count
/// (CONFIRMED, and LOCKED which is only reachable from CONFIRMED). Existing plans are kept in step
/// automatically whenever a counted order changes, so nobody has to click "Bestellmengen aktualisieren".</summary>
public static class ProductionPlanSync
{
    public static readonly OrderStatus[] CountedStatuses = [OrderStatus.CONFIRMED, OrderStatus.LOCKED];

    public static async Task<Dictionary<Guid, int>> AggregateAsync(DailyGourmetDbContext db, DateOnly date, Guid locationId, CancellationToken ct)
    {
        var rows = await db.OrderItems
            .Where(oi => oi.Date == date && CountedStatuses.Contains(oi.Order.Status) && oi.Order.Facility.LocationId == locationId)
            .GroupBy(oi => oi.RecipeId)
            .Select(g => new { RecipeId = g.Key, Total = g.Sum(x => x.Portions) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.RecipeId, r => r.Total);
    }

    /// <summary>Re-applies the aggregate to an already loaded plan (Items included). New recipes get
    /// a fresh item; recipes no longer ordered drop to 0 but keep their row (work status, adjustments).</summary>
    public static void Apply(DailyGourmetDbContext db, ProductionPlan plan, Dictionary<Guid, int> quantities)
    {
        var now = DateTime.UtcNow;
        foreach (var item in plan.Items)
        {
            var qty = quantities.TryGetValue(item.RecipeId, out var q) ? q : 0;
            if (item.OrderedQuantity == qty) continue;
            item.OrderedQuantity = qty;
            item.UpdatedAt = now;
        }
        foreach (var (recipeId, quantity) in quantities)
            if (!plan.Items.Any(i => i.RecipeId == recipeId))
            {
                var item = new ProductionPlanItem { Id = Guid.NewGuid(), ProductionPlanId = plan.Id, RecipeId = recipeId, OrderedQuantity = quantity, Status = ProductionItemStatus.PLANNED, WorkStatus = WorkStatus.OFFEN, CreatedAt = now };
                db.ProductionPlanItems.Add(item);
                plan.Items.Add(item);
            }
    }

    /// <summary>Refreshes every existing production plan of the facility's location on the given
    /// dates. Call after SaveChanges, so the aggregate sees the order's new state; saves itself.</summary>
    public static async Task RefreshAsync(DailyGourmetDbContext db, Guid facilityId, IEnumerable<DateOnly> dates, CancellationToken ct)
    {
        var dateList = dates.Distinct().ToList();
        if (dateList.Count == 0) return;
        var locationId = await db.Facilities.Where(f => f.Id == facilityId).Select(f => (Guid?)f.LocationId).FirstOrDefaultAsync(ct);
        if (locationId is null) return;

        var plans = await db.ProductionPlans.Include(p => p.Items)
            .Where(p => p.LocationId == locationId && dateList.Contains(p.Date))
            .ToListAsync(ct);
        if (plans.Count == 0) return;

        foreach (var plan in plans)
            Apply(db, plan, await AggregateAsync(db, plan.Date, plan.LocationId, ct));
        await db.SaveChangesAsync(ct);
    }
}
