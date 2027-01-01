using System.Data;
using System.Data.Common;
using CoopMarket.Api.Email;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Commerce;
using CoopMarket.Api.Modules.Commerce.Data;
using CoopMarket.Api.Modules.Exchanges;
using CoopMarket.Api.Modules.Members;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Modules.Moderation;
using CoopMarket.Api.Modules.Ordering;
using CoopMarket.Api.Modules.Sharing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CoopMarket.Api.UnitTests;

internal static class MembersLifecycleTestSupport
{
    public const string UnusedSqlServer = "Server=127.0.0.1,1;Database=Unused;Connect Timeout=1";
    public static readonly DateTimeOffset BaseTime = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    public static MembersDbContext CreateMembersDb(params IInterceptor[] interceptors)
    {
        DbContextOptions<MembersDbContext> options = new DbContextOptionsBuilder<MembersDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptors)
            .Options;
        return new MembersDbContext(options);
    }

    public static AlertsDbContext CreateAlertsDb(params IInterceptor[] interceptors)
    {
        DbContextOptions<AlertsDbContext> options = new DbContextOptionsBuilder<AlertsDbContext>()
            .UseSqlServer(UnusedSqlServer)
            .AddInterceptors(interceptors)
            .Options;
        return new AlertsDbContext(options);
    }

    public static AlertInbox CreateAlertInbox(
        AlertsDbContext db,
        IMemberDirectory? members = null,
        IApiEmailSender? emailSender = null)
    {
        IMemberDirectory directory = members ?? new StubMemberDirectory();
        IApiEmailSender sender = emailSender ?? new StubApiEmailSender(isConfigured: false);
        return new AlertInbox(db, directory, sender, new AlertBatchDelivery(db, directory, sender));
    }

    public static DataSet EmptyDeparturesTable() => DeparturesTable();

    public static DataSet DeparturesTable(params Departure[] rows)
    {
        DataTable table = new("Departures");
        table.Columns.Add("AccountId", typeof(string));
        table.Columns.Add("ConfirmedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("DeleteAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("FinishedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("NextWarningAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("StartedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("WarningSentAtUtc", typeof(DateTimeOffset));
        foreach (Departure row in rows)
            table.Rows.Add(
                row.AccountId,
                (object?)row.ConfirmedAtUtc ?? DBNull.Value,
                (object?)row.DeleteAtUtc ?? DBNull.Value,
                (object?)row.FinishedAtUtc ?? DBNull.Value,
                row.MemberId,
                (object?)row.NextWarningAtUtc ?? DBNull.Value,
                row.StartedAtUtc,
                (object?)row.WarningSentAtUtc ?? DBNull.Value);
        DataSet set = new();
        set.Tables.Add(table);
        return set;
    }

    public static DataSet EmptySuspensionsTable() => SuspensionsTable();

    public static DataSet SuspensionsTable(params Suspension[] rows)
    {
        DataTable table = new("Suspensions");
        table.Columns.Add("Id", typeof(Guid));
        table.Columns.Add("CaseId", typeof(Guid));
        table.Columns.Add("EndedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("EndedBy", typeof(string));
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("MustApply", typeof(bool));
        table.Columns.Add("PrivateNote", typeof(string));
        table.Columns.Add("Reason", typeof(string));
        table.Columns.Add("StartedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("StartedBy", typeof(string));
        table.Columns.Add("Version", typeof(byte[]));
        foreach (Suspension row in rows)
            table.Rows.Add(
                row.Id,
                (object?)row.CaseId ?? DBNull.Value,
                (object?)row.EndedAtUtc ?? DBNull.Value,
                (object?)row.EndedBy ?? DBNull.Value,
                row.MemberId,
                row.MustApply,
                (object?)row.PrivateNote ?? DBNull.Value,
                row.Reason,
                row.StartedAtUtc,
                row.StartedBy,
                row.Version);
        DataSet set = new();
        set.Tables.Add(table);
        return set;
    }

    public static DataSet EmptyOutgoingAlertsTable()
    {
        DataTable table = new("OutgoingAlerts");
        table.Columns.Add("Id", typeof(long));
        table.Columns.Add("ActorId", typeof(Guid));
        table.Columns.Add("AlertId", typeof(Guid));
        table.Columns.Add("CreatedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("Kind", typeof(int));
        table.Columns.Add("MemberId", typeof(Guid));
        table.Columns.Add("SubjectId", typeof(Guid));
        table.Columns.Add("Title", typeof(string));
        DataSet set = new();
        set.Tables.Add(table);
        return set;
    }

    public static DataSet StandingRowTable(
        string? suspensionReason = null,
        DateTimeOffset? suspensionStartedAtUtc = null,
        DateTimeOffset? pauseStartedAtUtc = null,
        DateTimeOffset? pauseDeleteAtUtc = null,
        bool includeRow = true)
    {
        DataTable table = new("Standing");
        table.Columns.Add("Reason", typeof(string));
        table.Columns.Add("StartedAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("c", typeof(int));
        table.Columns.Add("StartedAtUtc0", typeof(DateTimeOffset));
        table.Columns.Add("DeleteAtUtc", typeof(DateTimeOffset));
        table.Columns.Add("c0", typeof(int));
        if (includeRow)
            table.Rows.Add(
                (object?)suspensionReason ?? DBNull.Value,
                (object?)suspensionStartedAtUtc ?? DBNull.Value,
                suspensionReason is not null ? 1 : DBNull.Value,
                (object?)pauseStartedAtUtc ?? DBNull.Value,
                (object?)pauseDeleteAtUtc ?? DBNull.Value,
                pauseStartedAtUtc is not null ? 1 : DBNull.Value);
        DataSet set = new();
        set.Tables.Add(table);
        return set;
    }

    public static DataSet ScalarBoolTable(bool value)
    {
        DataTable table = new("Scalar");
        table.Columns.Add("Value", typeof(bool));
        table.Rows.Add(value);
        DataSet set = new();
        set.Tables.Add(table);
        return set;
    }

    internal sealed class SuppressingConnectionInterceptor : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
            InterceptionResult.Suppress();

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }

    internal sealed class RecordingDatabaseInterceptor : DbConnectionInterceptor
    {
        private int _databaseAttempts;
        public int DatabaseAttempts => Volatile.Read(ref _databaseAttempts);

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new InvalidOperationException("Intercepted database access.");
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _databaseAttempts);
            throw new InvalidOperationException("Intercepted database access.");
        }
    }

    internal sealed record RecordedSqlCommand(string CommandText, object?[] ParameterValues);

    internal sealed class ScriptedDbCommandInterceptor : DbCommandInterceptor
    {
        private readonly Queue<Func<DbCommand, CancellationToken, DbDataReader>> _readers = new();
        private readonly Queue<Func<DbCommand, CancellationToken, int>> _nonQueries = new();
        private readonly Queue<Func<DbCommand, CancellationToken, object?>> _scalars = new();

        public List<RecordedSqlCommand> Commands { get; } = [];
        public List<string> NonQueryCommands { get; } = [];

        public ScriptedDbCommandInterceptor EnqueueReader(DataSet dataSet)
        {
            _readers.Enqueue((_, _) => dataSet.CreateDataReader());
            return this;
        }

        public ScriptedDbCommandInterceptor EnqueueReader(Func<DbCommand, CancellationToken, DbDataReader> factory)
        {
            _readers.Enqueue(factory);
            return this;
        }

        public ScriptedDbCommandInterceptor EnqueueNonQuery(int affectedRows = 1)
        {
            _nonQueries.Enqueue((_, _) => affectedRows);
            return this;
        }

        public ScriptedDbCommandInterceptor EnqueueNonQuery(Func<DbCommand, CancellationToken, int> handler)
        {
            _nonQueries.Enqueue(handler);
            return this;
        }

        public ScriptedDbCommandInterceptor EnqueueScalar(object? value)
        {
            _scalars.Enqueue((_, _) => value);
            return this;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
            InterceptionResult<DbDataReader>.SuppressWithResult(ExecuteReader(command, CancellationToken.None));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(ExecuteReader(command, cancellationToken)));

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
            InterceptionResult<int>.SuppressWithResult(ExecuteNonQuery(command, CancellationToken.None));

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(ExecuteNonQuery(command, cancellationToken)));

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result) =>
            InterceptionResult<object>.SuppressWithResult(ExecuteScalar(command, CancellationToken.None)!);

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult<object>.SuppressWithResult(ExecuteScalar(command, cancellationToken)!));

        private DbDataReader ExecuteReader(DbCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Record(command);
            return _readers.Dequeue()(command, cancellationToken);
        }

        private int ExecuteNonQuery(DbCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Record(command);
            NonQueryCommands.Add(command.CommandText);
            return _nonQueries.Count > 0 ? _nonQueries.Dequeue()(command, cancellationToken) : 1;
        }

        private object? ExecuteScalar(DbCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Record(command);
            return _scalars.Dequeue()(command, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            object?[] parameters = [.. command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value)];
            Commands.Add(new RecordedSqlCommand(command.CommandText, parameters));
        }
    }

    internal sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception, formatter(state, exception)));
    }

    internal sealed class StubMemberDirectory : IMemberDirectory
    {
        private readonly Dictionary<Guid, MemberSummary> _byId = [];
        private readonly Dictionary<string, MemberSummary> _byAccount = [];

        public StubMemberDirectory Add(string accountId, MemberSummary member)
        {
            _byId[member.Id] = member;
            _byAccount[accountId] = member;
            return this;
        }

        public Task<MemberSummary?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(_byId.GetValueOrDefault(id));

        public Task<Dictionary<Guid, string>> FindNamesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(ids.Where(_byId.ContainsKey).ToDictionary(id => id, id => _byId[id].DisplayName));

        public Task<Dictionary<Guid, string>> FindAccountIdsAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new Dictionary<Guid, string>());

        public Task<MemberSummary?> FindByAccountAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(_byAccount.GetValueOrDefault(accountId));
    }

    internal sealed class StubListingDirectory(
        List<string>? callLog = null,
        Func<Guid, CancellationToken, Task>? onErase = null,
        Func<Guid, bool, CancellationToken, Task>? onSetHidden = null) : IListingDirectory
    {
        public List<(Guid MemberId, bool IsHidden)> HiddenCalls { get; } = [];

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            callLog?.Add($"listings:hidden:{isHidden}");
            HiddenCalls.Add((memberId, isHidden));
            return onSetHidden is not null ? onSetHidden(memberId, isHidden, cancellationToken) : Task.CompletedTask;
        }

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
        {
            callLog?.Add("listings:erase");
            return onErase is not null ? onErase(memberId, cancellationToken) : Task.CompletedTask;
        }

        public Task<ListingOffer?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> ReserveAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task LendAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task CloseAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ReleaseAsync(Guid id, Guid exchangeId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task TakeDownAsync(Guid id, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    internal sealed class StubCommerceDirectory(
        List<string>? callLog = null,
        Func<Guid, CancellationToken, Task>? onErase = null,
        Func<Guid, bool, CancellationToken, Task>? onSetHidden = null) : ICommerceDirectory
    {
        public List<(Guid MemberId, bool IsHidden)> HiddenCalls { get; } = [];

        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            callLog?.Add($"commerce:hidden:{isHidden}");
            HiddenCalls.Add((memberId, isHidden));
            return onSetHidden is not null ? onSetHidden(memberId, isHidden, cancellationToken) : Task.CompletedTask;
        }

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
        {
            callLog?.Add("commerce:erase");
            return onErase is not null ? onErase(memberId, cancellationToken) : Task.CompletedTask;
        }

        public Task<HeldRoles> GetHeldRolesAsync(Guid memberId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<List<VisibleSeller>> VisibleSellersAsync(Guid[] businessIds, CancellationToken token) => throw new NotImplementedException();
        public Task<Dictionary<Guid, Guid>> FindOwnersAsync(Guid[] businessIds, CancellationToken token) => throw new NotImplementedException();
        public Task<SellerBusiness?> FindBusinessAsync(Guid memberId, CancellationToken token) => throw new NotImplementedException();
        public Task<SellerBusiness?> FindRepresentedAsync(Guid businessId, Guid salespersonId, CancellationToken token) => throw new NotImplementedException();
        public Task<SellerBusiness> EnsureBusinessAsync(Guid memberId, CancellationToken token) => throw new NotImplementedException();
    }

    internal sealed class StubMemberExchanges(
        List<string>? callLog = null,
        Func<Guid, CancellationToken, Task<bool>>? onTryLeave = null,
        Func<Guid, Guid, CancellationToken, Task>? onSuspend = null,
        Func<Guid, CancellationToken, Task>? onErase = null) : IMemberExchanges
    {
        public List<(Guid MemberId, Guid SuspensionId)> SuspendCalls { get; } = [];

        public Task SuspendAsync(Guid memberId, Guid suspensionId, CancellationToken cancellationToken)
        {
            callLog?.Add("exchanges:suspend");
            SuspendCalls.Add((memberId, suspensionId));
            return onSuspend is not null ? onSuspend(memberId, suspensionId, cancellationToken) : Task.CompletedTask;
        }

        public Task<bool> TryLeaveAsync(Guid memberId, CancellationToken cancellationToken)
        {
            callLog?.Add("exchanges:tryLeave");
            return onTryLeave is not null ? onTryLeave(memberId, cancellationToken) : Task.FromResult(true);
        }

        public Task CloseForBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
        {
            callLog?.Add("exchanges:erase");
            return onErase is not null ? onErase(memberId, cancellationToken) : Task.CompletedTask;
        }

        public Task<bool> HasCompletedExchangeAsync(Guid memberId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    internal sealed class StubOrderingDirectory(
        List<string>? callLog = null,
        Func<Guid, CancellationToken, Task<bool>>? onHasUnfinished = null,
        Func<Guid, CancellationToken, Task>? onErase = null) : IOrderingDirectory
    {
        public Task<bool> HasUnfinishedAsync(Guid memberId, CancellationToken token)
        {
            callLog?.Add("ordering:hasUnfinished");
            return onHasUnfinished is not null ? onHasUnfinished(memberId, token) : Task.FromResult(false);
        }

        public Task EraseAsync(Guid memberId, CancellationToken token)
        {
            callLog?.Add("ordering:erase");
            return onErase is not null ? onErase(memberId, token) : Task.CompletedTask;
        }

        public Task<CoopMarket.Api.Modules.Ordering.CreatedGroupInvoice[]> CreateGroupPurchaseInvoicesAsync(
            CoopMarket.Api.Modules.Ordering.CreateGroupInvoicesInput input, CancellationToken token) =>
            Task.FromResult<CoopMarket.Api.Modules.Ordering.CreatedGroupInvoice[]>([]);

        public Task<CoopMarket.Api.Modules.Ordering.RetailerOrderHistoryItem[]> FindRetailerPurchaseHistoryAsync(
            Guid wholesalerBusinessId, Guid retailerMemberId, CancellationToken token) =>
            Task.FromResult<CoopMarket.Api.Modules.Ordering.RetailerOrderHistoryItem[]>([]);

        public Task<CoopMarket.Api.Modules.Ordering.WholesalerOrderMetric[]> FindWholesalerSalesOrdersAsync(
            Guid wholesalerBusinessId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken token) =>
            Task.FromResult<CoopMarket.Api.Modules.Ordering.WholesalerOrderMetric[]>([]);

        public Task<Dictionary<(Guid WholesalerBusinessId, Guid BuyerMemberId), DateTimeOffset>> FindLastOrderDatesAsync(
            Guid[] wholesalerBusinessIds, Guid[] buyerMemberIds, CancellationToken token) =>
            Task.FromResult(new Dictionary<(Guid WholesalerBusinessId, Guid BuyerMemberId), DateTimeOffset>());
    }

    internal sealed class StubCatalogueDirectory(
        List<string>? callLog = null,
        Func<Guid, CancellationToken, Task>? onErase = null) : ICatalogueDirectory
    {
        public Task EraseAsync(Guid memberId, CancellationToken token)
        {
            callLog?.Add("catalogue:erase");
            return onErase is not null ? onErase(memberId, token) : Task.CompletedTask;
        }

        public Task CompleteProfileAsync(Guid businessId, CancellationToken token) => throw new NotImplementedException();
        public Task<List<VisibleSeller>> FindSellersAsync(Guid[] businessIds, Guid buyerId, CancellationToken token) => throw new NotImplementedException();
        public Task<Dictionary<Guid, ProductOffer>> FindOffersAsync(IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token) => throw new NotImplementedException();
        public Task<Dictionary<Guid, ProductOffer>> LockOffersAsync(DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, Guid buyerId, CommerceRole role, CancellationToken token) => throw new NotImplementedException();
        public Task ReserveAsync(DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, IReadOnlyDictionary<Guid, Guid> owners, CancellationToken token) => throw new NotImplementedException();
        public Task ReleaseAsync(DbTransaction transaction, IReadOnlyDictionary<Guid, int> quantities, bool hasLeft, CancellationToken token) => throw new NotImplementedException();
        public Task DeliverAlertsAsync(CancellationToken token) => throw new NotImplementedException();
        public Task<Dictionary<Guid, DeliveryOffer>> FindDeliveryAsync(Guid[] businessIds, CancellationToken token) => throw new NotImplementedException();
        public Task<RetailerDiscovery> FindRetailerDiscoveryAsync(
            Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token) =>
            Task.FromResult(new RetailerDiscovery(new HomeCategories([], [], []), []));
        public Task<CustomerDiscovery> FindCustomerDiscoveryAsync(
            Guid buyerId, string? county, Dictionary<Guid, int> purchases, CancellationToken token) =>
            Task.FromResult(new CustomerDiscovery(new HomeCategories([], [], []), [], [], [], new CustomerGroups(0, [], [])));
        public Task<CustomerNewsPage> FindCustomerNewsAsync(Guid buyerId, string? county, int page, CancellationToken token) =>
            Task.FromResult(new CustomerNewsPage([], false));
        public Task<ReferencedProductInfo[]> FindWholesalerProductsAsync(Guid businessId, Guid[] productIds, CancellationToken token) =>
            Task.FromResult<ReferencedProductInfo[]>([]);
        public Task<ReferencedProductInfo[]> ListWholesalerProductsAsync(Guid businessId, CancellationToken token) =>
            Task.FromResult<ReferencedProductInfo[]>([]);
        public Task<Dictionary<Guid, bool>> FindProductAvailabilityAsync(Guid[] productIds, CancellationToken token) =>
            Task.FromResult<Dictionary<Guid, bool>>([]);
    }

    internal sealed class StubEscalations(
        List<string>? callLog = null,
        bool isWaiting = true,
        Func<Guid, string, CancellationToken, Task>? onSettle = null) : IEscalations
    {
        public List<(Guid MemberId, string AccountId)> SettledCalls { get; } = [];

        public Task<bool> IsWaitingAsync(Guid caseId, Guid memberId, Guid? administratorId, CancellationToken cancellationToken) =>
            Task.FromResult(isWaiting);

        public Task SettleForSuspendedAsync(Guid memberId, string accountId, CancellationToken cancellationToken)
        {
            callLog?.Add("escalations:settle");
            SettledCalls.Add((memberId, accountId));
            return onSettle is not null ? onSettle(memberId, accountId, cancellationToken) : Task.CompletedTask;
        }
    }

    internal sealed class StubSignInAccounts(
        List<string>? callLog = null,
        Func<string, CancellationToken, Task>? onDelete = null) : ISignInAccounts
    {
        public List<string> DeletedAccounts { get; } = [];

        public Task DeleteAsync(string accountId, CancellationToken cancellationToken)
        {
            callLog?.Add($"accounts:delete:{accountId}");
            DeletedAccounts.Add(accountId);
            return onDelete is not null ? onDelete(accountId, cancellationToken) : Task.CompletedTask;
        }
    }

    internal sealed class StubAccountDetails(string? email = "member@coopmarket.test") : IAccountDetails
    {
        public Task<AccountDetails> GetAsync(string accountId, CancellationToken cancellationToken) =>
            Task.FromResult(new AccountDetails("Member", email, null, false, []));
    }

    internal sealed class StubProjectDirectory(List<string>? callLog = null) : IProjectDirectory
    {
        public Task SetHiddenAsync(Guid memberId, bool isHidden, CancellationToken cancellationToken)
        {
            callLog?.Add($"projects:hidden:{isHidden}");
            return Task.CompletedTask;
        }

        public Task EraseAsync(Guid memberId, CancellationToken cancellationToken)
        {
            callLog?.Add("projects:erase");
            return Task.CompletedTask;
        }
    }

    internal sealed class StubApiEmailSender(bool isConfigured) : IApiEmailSender
    {
        public bool IsConfigured => isConfigured;
        public List<ApiEmailMessage> SentMessages { get; } = [];

        public Task SendAsync(ApiEmailMessage message, CancellationToken cancellationToken)
        {
            SentMessages.Add(message);
            return Task.CompletedTask;
        }
    }
}
