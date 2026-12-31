using CoopMarket.Api.Modules.Catalogue.Data;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Members;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Catalogue;

internal sealed record DeliveryInput(Guid Version, bool Collection, Dictionary<string, decimal?>? Fees);

internal static class DeliveryEndpoints
{
    internal static readonly string[] Counties = [.. CoopMarket.Modules.DeliveryRegions.Counties];

    /// <summary>Takes a place like "Cobh, Co. Cork" apart. Places in Northern Ireland don't name their county.</summary>
    internal static (string Town, string? County) SplitPlace(string place)
    {
        int at = place.LastIndexOf(", ", StringComparison.Ordinal);
        string? county = at < 0 ? null : place[(at + 2)..].Replace("Co. ", "", StringComparison.Ordinal);
        return county is not null && Counties.Contains(county) ? (place[..at], county) : (place, null);
    }

    internal static void Map(RouteGroupBuilder seller)
    {
        seller.MapGet("/delivery", GetAsync);
        seller.MapPut("/delivery", SaveAsync);
    }

    private static async Task<IResult> GetAsync(HttpContext context, IMemberDirectory members,
        ICommerceDirectory commerce, CatalogueDbContext db, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        var business = await commerce.FindBusinessAsync(member.Id, token);
        if (business is { IsHidden: true })
            return Results.Forbid();

        var current = business is null ? null : await db.DeliverySettings.AsNoTracking().Include(s => s.Fees)
            .SingleOrDefaultAsync(s => s.BusinessId == business.Id, token);
        return Results.Ok(new
        {
            Version = current?.Version ?? Guid.Empty,
            Collection = current?.Collection ?? false,
            Fees = Counties.ToDictionary(county => county,
                county => current?.Fees.SingleOrDefault(f => f.County == county)?.Amount)
        });
    }

    private static async Task<IResult> SaveAsync(DeliveryInput input, HttpContext context, IMemberDirectory members,
        ICommerceDirectory commerce, CatalogueDbContext db, CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!AreFeesValid(input.Fees))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [""] = ["Use a listed county and a non-negative euro fee with at most two decimal places."]
            });
        var business = await commerce.EnsureBusinessAsync(member.Id, token);
        if (business.IsHidden)
            return Results.Forbid();
        var current = await db.DeliverySettings.Include(s => s.Fees).SingleOrDefaultAsync(
            s => s.BusinessId == business.Id, token);
        if ((current?.Version ?? Guid.Empty) != input.Version)
            return Results.Conflict();
        if (current is null)
        {
            current = new DeliverySettings { BusinessId = business.Id };
            db.DeliverySettings.Add(current);
        }
        current.Version = Guid.NewGuid();
        current.Collection = input.Collection;
        SyncFees(current, business.Id, input.Fees!);
        try
        {
            await db.SaveChangesAsync(token);
            return Results.NoContent();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
        catch (DbUpdateException error) when (SqlErrorChecks.IsDuplicatePrimaryKey(error))
        {
            return Results.Conflict();
        }
    }

    private static bool AreFeesValid(Dictionary<string, decimal?>? fees) =>
        fees is not null &&
        !fees.Keys.Except(Counties).Any() &&
        !fees.Values.OfType<decimal>().Any(f => f is < 0 or > 9999999999.99m || decimal.Round(f, 2) != f);

    private static void SyncFees(DeliverySettings settings, Guid businessId, Dictionary<string, decimal?> fees)
    {
        settings.Fees.RemoveAll(f => fees.GetValueOrDefault(f.County) is null);
        foreach (var (county, amount) in fees)
        {
            if (amount is not { } fee)
                continue;
            if (settings.Fees.SingleOrDefault(f => f.County == county) is { } existing)
                existing.Amount = fee;
            else
                settings.Fees.Add(new DeliveryFee { County = county, BusinessId = businessId, Amount = fee });
        }
    }
}
