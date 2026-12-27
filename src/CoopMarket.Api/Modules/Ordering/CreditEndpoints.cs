using CoopMarket.Api.Auth;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Ordering.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Ordering;

internal sealed record CreditInput(PaymentTerm BusinessTerm, PaymentTerm PrivateTerm, decimal? CreditLimit, string? PaymentInstructions);

internal sealed record BuyerInput(PaymentTerm? Term, LimitChoice LimitChoice, decimal? CreditLimit, BuyerStatus Status);

/// <summary>Sellers set payment terms and credit limits here, for everyone and for one buyer.</summary>
internal static class CreditEndpoints
{
    private const int PageSize = 25;

    public static void MapCreditEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/credit")
            .RequireAuthorization(CoopMarketAuthPolicies.ApiScopePolicy)
            .RequireCommerceRole(CommerceRole.Wholesaler, CommerceRole.Retailer)
            .WithTags(OrderingModule.Name);
        group.MapGet("/", ShowAsync);
        group.MapPut("/", SaveAsync);
        group.MapGet("/buyers/{id:guid}", ShowBuyerAsync);
        group.MapPut("/buyers/{id:guid}", SaveBuyerAsync);
    }

    private static async Task<IResult> ShowAsync(
        int? number, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce, OrderingDbContext db,
        BuyerAccounts accounts, CancellationToken token)
    {
        if (number is < 1 or > 1_000_000)
            return Results.BadRequest();
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        SellerBusiness? business = await commerce.FindBusinessAsync(member.Id, token);
        if (business is { IsHidden: true })
            return Results.Forbid();

        CreditSettings settings = new();
        BuyerAccount[] page = [];
        Dictionary<Guid, BuyerDebt> debts = [];
        if (business is not null)
        {
            settings = await db.CreditSettings.AsNoTracking()
                .SingleOrDefaultAsync(set => set.BusinessId == business.Id, token) ?? settings;
            page = await db.BuyerAccounts.AsNoTracking().Where(account => account.BusinessId == business.Id)
                .OrderByDescending(account => account.CreatedAtUtc).ThenBy(account => account.BuyerId)
                .Skip(((number ?? 1) - 1) * PageSize).Take(PageSize + 1).ToArrayAsync(token);
            debts = await accounts.FindDebtsAsync(business.Id, [.. page.Select(account => account.BuyerId)], token);
        }

        Dictionary<Guid, string> names = await members.FindNamesAsync([.. page.Select(account => account.BuyerId)], token);
        return Results.Ok(new
        {
            settings.BusinessTerm, settings.PrivateTerm, settings.CreditLimit, settings.PaymentInstructions,
            Buyers = page.Take(PageSize).Select(account => Describe(account, names, debts.GetValueOrDefault(account.BuyerId))),
            HasMore = page.Length > PageSize
        });
    }

    private static async Task<IResult> SaveAsync(
        CreditInput input, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce, OrderingDbContext db,
        CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return Results.Forbid();
        if (!Enum.IsDefined(input.BusinessTerm) || !Enum.IsDefined(input.PrivateTerm))
            return Results.BadRequest();
        if (LimitError(input.CreditLimit) is { } error)
            return error;
        string? instructions = string.IsNullOrWhiteSpace(input.PaymentInstructions)
            ? null
            : input.PaymentInstructions.Trim().ReplaceLineEndings("\n");
        if (instructions?.Length > Invoice.InstructionsLimit)
            return Invalid(
                $"Use at most {Invoice.InstructionsLimit} characters.", nameof(CreditSettings.PaymentInstructions));
        SellerBusiness business = await commerce.EnsureBusinessAsync(member.Id, token);
        if (business.IsHidden)
            return Results.Forbid();

        CreditSettings? settings = await db.CreditSettings.SingleOrDefaultAsync(set => set.BusinessId == business.Id, token);
        if (settings is null)
        {
            settings = new CreditSettings { BusinessId = business.Id };
            db.CreditSettings.Add(settings);
        }

        settings.BusinessTerm = input.BusinessTerm;
        settings.PrivateTerm = input.PrivateTerm;
        settings.CreditLimit = input.CreditLimit;
        settings.PaymentInstructions = instructions;
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException failed) when (SqlErrorChecks.IsDuplicatePrimaryKey(failed))
        {
            // The form was sent twice, the first time ever.
            return Results.Conflict();
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ShowBuyerAsync(
        Guid id, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce, OrderingDbContext db,
        BuyerAccounts accounts, CancellationToken token)
    {
        (BuyerAccount? account, IResult? refusal) = await FindBuyerAsync(id, context, members, commerce, db, token);
        if (account is null)
            return refusal!;
        Dictionary<Guid, BuyerDebt> debts = await accounts.FindDebtsAsync(account.BusinessId, [id], token);
        return Results.Ok(Describe(account, await members.FindNamesAsync([id], token), debts.GetValueOrDefault(id)));
    }

    private static async Task<IResult> SaveBuyerAsync(
        Guid id, BuyerInput input, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce,
        OrderingDbContext db, CancellationToken token)
    {
        if (input.Term is { } term && !Enum.IsDefined(term) || !Enum.IsDefined(input.LimitChoice) || !Enum.IsDefined(input.Status))
            return Results.BadRequest();
        decimal? limit = input.LimitChoice == LimitChoice.Own ? input.CreditLimit : null;
        if (input.LimitChoice == LimitChoice.Own && limit is null)
            return Invalid("Enter the credit limit for this buyer.");
        if (LimitError(limit) is { } error)
            return error;
        (BuyerAccount? account, IResult? refusal) = await FindBuyerAsync(id, context, members, commerce, db, token);
        if (account is null)
            return refusal!;

        account.Term = input.Term;
        account.LimitChoice = input.LimitChoice;
        account.CreditLimit = limit;
        account.Status = input.Status;
        await db.SaveChangesAsync(token);
        return Results.NoContent();
    }

    /// <summary>Only finds buyers of the member's own business.</summary>
    private static async Task<(BuyerAccount? Account, IResult? Refusal)> FindBuyerAsync(
        Guid buyerId, HttpContext context, IMemberDirectory members, ICommerceDirectory commerce, OrderingDbContext db,
        CancellationToken token)
    {
        if (await members.FindAsync(context.User, token) is not { } member)
            return (null, Results.Forbid());
        SellerBusiness? business = await commerce.FindBusinessAsync(member.Id, token);
        if (business is { IsHidden: true })
            return (null, Results.Forbid());
        BuyerAccount? account = business is null ? null : await db.BuyerAccounts.SingleOrDefaultAsync(
            existing => existing.BusinessId == business.Id && existing.BuyerId == buyerId, token);
        return (account, account is null ? Results.NotFound() : null);
    }

    private static object Describe(BuyerAccount account, Dictionary<Guid, string> names, BuyerDebt? debt) => new
    {
        Id = account.BuyerId, Name = names.GetValueOrDefault(account.BuyerId), account.Term, account.LimitChoice,
        account.CreditLimit, account.Status, Owed = debt?.Owed ?? 0, UnpaidInvoices = debt?.Invoices ?? 0, OldestUnpaidOn = debt?.OldestOn,
        IsAtRisk = account.AtRiskSinceUtc is not null
    };

    private static IResult? LimitError(decimal? limit) =>
        limit is not { } amount || (amount is >= 0 and <= 9999999999.99m && decimal.Round(amount, 2) == amount)
            ? null
            : Invalid("Enter an amount in euro of 0 or more, with at most two decimal places.");

    private static IResult Invalid(string message, string field = nameof(CreditSettings.CreditLimit)) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
