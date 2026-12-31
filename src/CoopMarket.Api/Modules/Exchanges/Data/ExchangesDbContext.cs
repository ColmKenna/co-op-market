using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Sharing.Data;
using Microsoft.EntityFrameworkCore;

namespace CoopMarket.Api.Modules.Exchanges.Data;

internal sealed class ExchangesDbContext(DbContextOptions<ExchangesDbContext> options) : DbContext(options)
{
    public const string Schema = "exchanges";

    private const int AccountIdMaxLength = 450;

    public DbSet<ListingRequest> Requests => Set<ListingRequest>();
    public DbSet<Exchange> Exchanges => Set<Exchange>();
    public DbSet<ExchangeMessage> Messages => Set<ExchangeMessage>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Claim> Claims => Set<Claim>();
    public DbSet<ClaimStatement> ClaimStatements => Set<ClaimStatement>();
    public DbSet<ClaimQuestion> ClaimQuestions => Set<ClaimQuestion>();
    public DbSet<ClaimPhoto> ClaimPhotos => Set<ClaimPhoto>();
    public DbSet<PayoutAccount> PayoutAccounts => Set<PayoutAccount>();
    public DbSet<SharingRefund> Refunds => Set<SharingRefund>();
    public DbSet<OutgoingAlert> OutgoingAlerts => Set<OutgoingAlert>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutgoingAlerts();

        modelBuilder.Entity<ListingRequest>(request =>
        {
            request.Property(x => x.Id).ValueGeneratedNever();
            request.Property(x => x.ListingTitle).HasMaxLength(Listing.TitleMaxLength);
            request.Property(x => x.Purpose).HasMaxLength(ListingRequest.PurposeMaxLength);
            request.Property(x => x.Timing).HasMaxLength(ListingRequest.TimingMaxLength);
            request.Property(x => x.Version).IsRowVersion();
            // One open request for a listing at a time. Also finds a listing's open requests.
            request.HasIndex(x => new { x.ListingId, x.SeekerId }).IsUnique().HasFilter($"[Status] = {(int)RequestStatus.Open}");
            request.HasIndex(x => new { x.ListingId, x.Status });
            request.HasIndex(x => x.ExpiresAtUtc).HasFilter($"[Status] = {(int)RequestStatus.Open}");
            request.HasIndex(x => x.RemindAtUtc).HasFilter($"[Status] = {(int)RequestStatus.Open} AND [RemindAtUtc] IS NOT NULL");
            request.HasIndex(x => new { x.SeekerId, x.Status, x.CreatedAtUtc })
                .IsDescending(false, false, true)
                .IncludeProperties(x => new { x.ListingId, x.ExpiresAtUtc });
            request.HasIndex(x => new { x.SharerId, x.Status, x.CreatedAtUtc })
                .IsDescending(false, false, true)
                .IncludeProperties(x => new { x.ListingId, x.ExpiresAtUtc });
            request.HasOne(x => x.Exchange).WithOne(x => x.Request).HasForeignKey<Exchange>(x => x.Id);
        });

        modelBuilder.Entity<Exchange>(exchange =>
        {
            exchange.Property(x => x.Id).ValueGeneratedNever();
            exchange.Property(x => x.CloseReason).HasMaxLength(Exchange.ReasonMaxLength);
            exchange.Property(x => x.Version).IsRowVersion();
            exchange.OwnsOne(x => x.Payment, payment =>
            {
                payment.Property(x => x.SessionId).HasMaxLength(255);
                payment.HasIndex(x => x.SessionId).IsUnique().HasFilter("[Payment_SessionId] IS NOT NULL");
                payment.HasIndex(x => x.NextCheckAtUtc).HasFilter("[Payment_NextCheckAtUtc] IS NOT NULL");
                payment.Property(x => x.TransferId).HasMaxLength(255);
                // Finds what Payouts.IsWaiting describes. SQL Server doesn't use it unless it includes TransferId, although the
                // filter already says that it is null.
                payment.HasIndex(x => new { x.NextTransferAtUtc, x.PaidAtUtc })
                    .HasFilter(
                        "[Payment_PaidAtUtc] IS NOT NULL AND [Payment_TransferId] IS NULL AND " +
                        $"[Status] IN ({(int)ExchangeStatus.OnLoan}, {(int)ExchangeStatus.Completed}, {(int)ExchangeStatus.NotReturned})")
                    .IncludeProperties(x => new { x.TransferId, x.NetCents, x.RefundCents, x.PlatformRefundCents });
            });
            exchange.OwnsOne(x => x.HandoverPlan, plan => plan.Property(x => x.Place).HasMaxLength(HandoverPlan.PlaceMaxLength));
            exchange.HasIndex(x => x.MustUpdateListing).HasFilter("[MustUpdateListing] = 1");
            exchange.HasIndex(x => x.DueOn)
                .HasFilter($"[Status] = {(int)ExchangeStatus.OnLoan} AND [IsOverdueAlertSent] = 0");
            exchange.HasIndex(x => x.RemindOn)
                .HasFilter($"[Status] = {(int)ExchangeStatus.OnLoan} AND [RemindOn] IS NOT NULL");
            exchange.HasIndex(x => x.ClosedById)
                .HasFilter("[ClosedById] IS NOT NULL");
        });

        modelBuilder.Entity<PayoutAccount>(account =>
        {
            account.HasKey(x => x.MemberId);
            account.Property(x => x.MemberId).ValueGeneratedNever();
            account.Property(x => x.AccountId).HasMaxLength(255);
            account.Property(x => x.FailedPayoutId).HasMaxLength(255);
            account.Property(x => x.Version).IsRowVersion();
            account.HasIndex(x => x.AccountId).IsUnique();
            account.HasIndex(x => x.NextCheckAtUtc).HasFilter("[NextCheckAtUtc] IS NOT NULL");
        });

        modelBuilder.Entity<SharingRefund>(refund =>
        {
            refund.Property(x => x.Id).ValueGeneratedNever();
            refund.Property(x => x.StripeId).HasMaxLength(255);
            refund.Property(x => x.SettledBy).HasMaxLength(AccountIdMaxLength);
            refund.Property(x => x.Version).IsRowVersion();
            refund.HasOne(x => x.Exchange).WithMany(x => x.Refunds).HasForeignKey(x => x.ExchangeId);
            refund.HasIndex(x => x.NextStepAtUtc).HasFilter("[NextStepAtUtc] IS NOT NULL");
            refund.HasIndex(x => x.FailedAtUtc).HasFilter("[FailedAtUtc] IS NOT NULL AND [SettledAtUtc] IS NULL");
        });

        modelBuilder.Entity<Review>(review =>
        {
            review.HasKey(x => new { x.ExchangeId, x.AuthorId });
            review.Property(x => x.Comment).HasMaxLength(Review.CommentMaxLength);
            review.HasOne<Exchange>().WithMany().HasForeignKey(x => x.ExchangeId);
            review.HasIndex(x => new { x.SubjectId, x.CreatedAtUtc });
            review.HasIndex(x => new { x.AuthorId, x.CreatedAtUtc });
        });

        modelBuilder.Entity<Claim>(claim =>
        {
            claim.Property(x => x.Id).ValueGeneratedNever();
            claim.Property(x => x.Wanted).HasMaxLength(Claim.WantedMaxLength);
            claim.Property(x => x.Reason).HasMaxLength(Claim.ReasonMaxLength);
            claim.Property(x => x.DecidedBy).HasMaxLength(AccountIdMaxLength);
            claim.Property(x => x.Version).IsRowVersion();
            claim.HasOne(x => x.Exchange).WithMany().HasForeignKey(x => x.ExchangeId);
            // One open claim about a loan at a time.
            claim.HasIndex(x => x.ExchangeId, "IX_Claims_Open").IsUnique().HasFilter("[ClosedAtUtc] IS NULL");
            claim.HasIndex(x => x.ExchangeId);
            claim.HasIndex(x => new { x.RaisedAtUtc, x.Id }, "IX_Claims_OpenQueue")
                .HasFilter("[ClosedAtUtc] IS NULL");
            claim.HasIndex(x => new { x.ClosedAtUtc, x.Id }, "IX_Claims_ClosedAtUtc")
                .IsDescending(true, false);
        });

        modelBuilder.Entity<ClaimStatement>(statement =>
        {
            statement.Property(x => x.Id).ValueGeneratedNever();
            statement.Property(x => x.Text).HasMaxLength(ClaimStatement.TextMaxLength);
            statement.HasOne<Claim>().WithMany(x => x.Statements).HasForeignKey(x => x.ClaimId);
            statement.HasIndex(x => x.AuthorId);
        });

        modelBuilder.Entity<ClaimQuestion>(question =>
        {
            question.Property(x => x.Id).ValueGeneratedNever();
            question.Property(x => x.Text).HasMaxLength(ClaimQuestion.TextMaxLength);
            question.Property(x => x.AskedBy).HasMaxLength(AccountIdMaxLength);
            question.HasOne<Claim>().WithMany(x => x.Questions).HasForeignKey(x => x.ClaimId);
        });

        modelBuilder.Entity<ClaimPhoto>(photo =>
        {
            photo.Property(x => x.Id).ValueGeneratedNever();
            photo.HasOne<ClaimStatement>().WithMany(x => x.Photos).HasForeignKey(x => x.StatementId);
        });

        modelBuilder.Entity<ExchangeMessage>(message =>
        {
            message.Property(x => x.Id).ValueGeneratedNever();
            message.HasIndex(x => x.MustErase).HasFilter("[MustErase] = 1");
            message.Property(x => x.Text).HasMaxLength(ExchangeMessage.TextMaxLength);
            message.Property(x => x.InReturn).HasMaxLength(ExchangeMessage.InReturnMaxLength);
            message.HasOne<Exchange>().WithMany().HasForeignKey(x => x.ExchangeId);
            message.HasIndex(x => new { x.ExchangeId, x.SentAtUtc });
            message.HasIndex(x => x.AuthorId)
                .HasFilter("[IsDeleted] = 0")
                .IncludeProperties(x => x.ExchangeId);
        });
    }
}
