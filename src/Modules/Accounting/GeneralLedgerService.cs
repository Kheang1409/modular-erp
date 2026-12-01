using System.Diagnostics;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Observability;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using static Microsoft.EntityFrameworkCore.EF;

namespace Erp.Modules.Accounting;

public interface IGeneralLedgerService
{
    Task<JournalEntryPage> ListAsync(int page = 1, int pageSize = 25, CancellationToken cancellationToken = default);
    Task<JournalEntryPage> SearchAsync(JournalEntryQuery query, CancellationToken cancellationToken);
    Task<JournalEntryDto> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<JournalEntryDto> CreateAsync(JournalEntryRequest request, CancellationToken cancellationToken);
    Task<JournalEntryDto> PostAsync(Guid id, PostJournalEntryRequest request, CancellationToken cancellationToken);
    Task<JournalEntryDto> ReverseAsync(Guid id, ReverseJournalEntryRequest request, CancellationToken cancellationToken);
}

public sealed class GeneralLedgerService(AccountingDbContext db, ITenantContext tenant, ICompanyContext company, IClock clock,
    IAuditLogWriter audit, IOutboxWriter outbox, IBusinessTransactionCoordinator transactions, ILogger<GeneralLedgerService> logger) : IGeneralLedgerService
{
    // Compiled queries for hot search paths (MED-05) - base entity queries
    private static readonly Func<AccountingDbContext, Guid, Guid, IQueryable<JournalEntry>> CompiledSearchAllBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, JournalEntryState, IQueryable<JournalEntry>> CompiledSearchByStateBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, JournalEntryState state) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.State == state)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, DateOnly, IQueryable<JournalEntry>> CompiledSearchByFromDateBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, DateOnly fromDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.BusinessDate >= fromDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, DateOnly, IQueryable<JournalEntry>> CompiledSearchByToDateBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, DateOnly toDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.BusinessDate <= toDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, JournalEntryState, DateOnly, DateOnly, IQueryable<JournalEntry>> CompiledSearchByStateAndDateRangeBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, JournalEntryState state, DateOnly fromDate, DateOnly toDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.State == state && e.BusinessDate >= fromDate && e.BusinessDate <= toDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, JournalEntryState, DateOnly, IQueryable<JournalEntry>> CompiledSearchByStateAndFromDateBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, JournalEntryState state, DateOnly fromDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.State == state && e.BusinessDate >= fromDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, JournalEntryState, DateOnly, IQueryable<JournalEntry>> CompiledSearchByStateAndToDateBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, JournalEntryState state, DateOnly toDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.State == state && e.BusinessDate <= toDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    private static readonly Func<AccountingDbContext, Guid, Guid, DateOnly, DateOnly, IQueryable<JournalEntry>> CompiledSearchByDateRangeBase =
        CompileQuery((AccountingDbContext db, Guid tenantId, Guid companyId, DateOnly fromDate, DateOnly toDate) =>
            db.JournalEntries.AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.CompanyId == companyId && e.BusinessDate >= fromDate && e.BusinessDate <= toDate)
                .OrderByDescending(e => e.BusinessDate).ThenByDescending(e => e.CreatedAtUtc));

    public async Task<JournalEntryPage> ListAsync(int page = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var q = db.JournalEntries.AsNoTracking();
        var total = await q.LongCountAsync(cancellationToken);

        var entries = await q.Include(x => x.Lines)
            .OrderByDescending(x => x.BusinessDate)
            .ThenByDescending(x => x.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var reversals = await ReversalMap(db, cancellationToken);

        var items = entries.Select(x => Dto(x, reversals.TryGetValue(x.Id, out var reversalId) ? reversalId : null)).ToList();

        return new JournalEntryPage(items, total, page, pageSize);
    }

    public async Task<JournalEntryPage> SearchAsync(JournalEntryQuery query, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required.");
        var companyId = company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");

        // Use compiled query for base filtering, then apply search and sorting
        IQueryable<JournalEntry> q;

        if (query.State.HasValue && query.FromDate.HasValue && query.ToDate.HasValue)
        {
            q = CompiledSearchByStateAndDateRangeBase(db, tenantId, companyId, query.State.Value, query.FromDate.Value, query.ToDate.Value);
        }
        else if (query.State.HasValue && query.FromDate.HasValue)
        {
            q = CompiledSearchByStateAndFromDateBase(db, tenantId, companyId, query.State.Value, query.FromDate.Value);
        }
        else if (query.State.HasValue && query.ToDate.HasValue)
        {
            q = CompiledSearchByStateAndToDateBase(db, tenantId, companyId, query.State.Value, query.ToDate.Value);
        }
        else if (query.FromDate.HasValue && query.ToDate.HasValue)
        {
            q = CompiledSearchByDateRangeBase(db, tenantId, companyId, query.FromDate.Value, query.ToDate.Value);
        }
        else if (query.State.HasValue)
        {
            q = CompiledSearchByStateBase(db, tenantId, companyId, query.State.Value);
        }
        else if (query.FromDate.HasValue)
        {
            q = CompiledSearchByFromDateBase(db, tenantId, companyId, query.FromDate.Value);
        }
        else if (query.ToDate.HasValue)
        {
            q = CompiledSearchByToDateBase(db, tenantId, companyId, query.ToDate.Value);
        }
        else
        {
            q = CompiledSearchAllBase(db, tenantId, companyId);
        }

        // Apply search filter (cannot be compiled due to dynamic search term)
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            q = q.Where(x => x.Number.Contains(search) || x.Description.Contains(search));
        }

        // Get total count before pagination
        var total = await q.LongCountAsync(cancellationToken);

        // Apply sorting
        var sort = query.Sort?.ToLowerInvariant() ?? "businessDate";
        var descending = query.Descending;
        q = (sort, descending) switch
        {
            ("businessDate", true) => q.OrderByDescending(x => x.BusinessDate).ThenByDescending(x => x.CreatedAtUtc),
            ("businessDate", false) => q.OrderBy(x => x.BusinessDate).ThenBy(x => x.CreatedAtUtc),
            ("createdAt", true) => q.OrderByDescending(x => x.CreatedAtUtc),
            ("createdAt", false) => q.OrderBy(x => x.CreatedAtUtc),
            ("number", true) => q.OrderByDescending(x => x.Number),
            ("number", false) => q.OrderBy(x => x.Number),
            _ => q.OrderByDescending(x => x.BusinessDate).ThenByDescending(x => x.CreatedAtUtc)
        };

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        // Apply Include after sorting/pagination to preserve IIncludableQueryable
        var entries = await q.Include(x => x.Lines).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var reversals = await ReversalMap(db, cancellationToken);

        var items = entries.Select(x => Dto(x, reversals.TryGetValue(x.Id, out var reversalId) ? reversalId : null)).ToList();

        return new JournalEntryPage(items, total, page, pageSize);
    }

    public async Task<JournalEntryDto> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var entry = await Find(db, id, cancellationToken);
        var reversedBy = await db.JournalEntries.AsNoTracking().Where(x => x.ReversesEntryId == id).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        return Dto(entry, reversedBy);
    }

    public async Task<JournalEntryDto> CreateAsync(JournalEntryRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.journal_entry.create", ActivityKind.Internal);
        try
        {
            ValidateRequest(request);
            var key = CleanKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();

            if (key is not null)
            {
                var existing = await txDb.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x => x.IdempotencyKey == key, cancellationToken);
                if (existing is not null)
                {
                    var replay = Dto(existing, null);
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
            }

            var journal = await txDb.Journals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.JournalId && x.IsActive, cancellationToken) ?? throw Error("journalId", "An active journal is required.");
            var accountIds = request.Lines!.Select(x => x.AccountId).Distinct().ToArray();
            var accounts = await txDb.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
            if (accounts.Count != accountIds.Length || accounts.Values.Any(x => !x.IsActive || !x.AllowDirectPosting)) throw Error("lines", "Every line must reference an active direct-posting account.");
            var now = clock.UtcNow;
            var id = Guid.NewGuid();
            var entry = new JournalEntry { Id = id, TenantId = Tenant(), CompanyId = Company(), Number = $"JE-{now:yyyyMMdd}-{id.ToString("N")[..8].ToUpperInvariant()}", JournalId = journal.Id, BusinessDate = request.BusinessDate, Description = request.Description!.Trim(), CurrencyCode = request.CurrencyCode!.Trim().ToUpperInvariant(), ExchangeRate = request.ExchangeRate, State = JournalEntryState.Draft, IdempotencyKey = key, CreatedAtUtc = now, ConcurrencyStamp = Stamp() };
            var sequence = 0;
            foreach (var line in request.Lines!)
            {
                var account = accounts[line.AccountId];
                entry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = entry.TenantId, CompanyId = entry.CompanyId, JournalEntryId = id, Sequence = ++sequence, AccountId = account.Id, AccountCode = account.Code, AccountName = account.Name, Description = line.Description?.Trim() ?? string.Empty, Debit = Money(line.Debit), Credit = Money(line.Credit), BaseDebit = Money(line.Debit * request.ExchangeRate), BaseCredit = Money(line.Credit * request.ExchangeRate) });
            }
            txDb.JournalEntries.Add(entry);
            await Save(txDb, cancellationToken);
            await Audit("accounting.entry.created", entry, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.journal_entry_id", entry.Id.ToString());
            activity?.SetTag("erp.journal_entry_number", entry.Number);
            activity?.SetTag("erp.line_count", entry.Lines.Count);

            AccountingLog.JournalEntryCreated(logger, entry.Id, entry.Number, entry.Lines.Count);
            var result = Dto(entry, null);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<JournalEntryDto> PostAsync(Guid id, PostJournalEntryRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.journal_entry.post", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();

            var prior = await txDb.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x => x.PostingKey == key, cancellationToken);
            if (prior is not null)
            {
                if (prior.Id != id) throw Error("idempotencyKey", "This posting key belongs to another journal entry.");
                var replay = Dto(prior, null);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            var entry = await Find(txDb, id, cancellationToken);
            if (entry.State == JournalEntryState.Posted)
            {
                var replay = Dto(entry, null);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            Check(entry.ConcurrencyStamp, request.ConcurrencyStamp);
            await EnsureOpen(txDb, entry.BusinessDate, cancellationToken);
            ValidateBalance(entry.Lines.Select(x => (x.Debit, x.Credit)));
            entry.State = JournalEntryState.Posted;
            entry.PostingKey = key;
            entry.PostedAtUtc = clock.UtcNow;
            entry.ConcurrencyStamp = Stamp();
            await Save(txDb, cancellationToken);
            outbox.Add(new JournalEntryPostedEvent(Guid.NewGuid(), clock.UtcNow, entry.Id, entry.Number, entry.BusinessDate, entry.CurrencyCode));
            await Audit("accounting.entry.posted", entry, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.journal_entry_id", entry.Id.ToString());
            activity?.SetTag("erp.journal_entry_number", entry.Number);

            AccountingLog.JournalEntryPosted(logger, entry.Id, entry.Number, GetCurrentUserId());
            var result = Dto(entry, null);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<JournalEntryDto> ReverseAsync(Guid id, ReverseJournalEntryRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.journal_entry.reverse", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
            if (description?.Length > 500) throw Error("description", "Reversal description is limited to 500 characters.");
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();

            await LockReversalAsync(txDb, id, key, cancellationToken);
            var prior = await txDb.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x => x.IdempotencyKey == key, cancellationToken);
            if (prior is not null)
            {
                if (prior.ReversesEntryId != id)
                    throw Error("idempotencyKey", "This reversal key was already used for another journal entry.");
                var originalNumber = await txDb.JournalEntries.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => x.Number).SingleOrDefaultAsync(cancellationToken);
                var requestedDescription = description ?? $"Reversal of {originalNumber}";
                if (originalNumber is null || prior.BusinessDate != request.BusinessDate ||
                    !StringComparer.Ordinal.Equals(prior.Description, requestedDescription))
                    throw Error("idempotencyKey", "This reversal key was already used for a different reversal request.");
                var replay = Dto(prior, null);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            var original = await Find(txDb, id, cancellationToken);
            if (original.State != JournalEntryState.Posted) throw Error("state", "Only posted entries can be reversed.");
            if (await txDb.JournalEntries.AnyAsync(x => x.ReversesEntryId == id, cancellationToken)) throw Error("state", "This entry has already been reversed.");
            await EnsureOpen(txDb, request.BusinessDate, cancellationToken);
            var now = clock.UtcNow;
            var reversalId = Guid.NewGuid();
            var reversal = new JournalEntry { Id = reversalId, TenantId = Tenant(), CompanyId = Company(), Number = $"RV-{now:yyyyMMdd}-{reversalId.ToString("N")[..8].ToUpperInvariant()}", JournalId = original.JournalId, BusinessDate = request.BusinessDate, Description = description ?? $"Reversal of {original.Number}", CurrencyCode = original.CurrencyCode, ExchangeRate = original.ExchangeRate, State = JournalEntryState.Posted, IdempotencyKey = key, PostingKey = $"reverse:{key}", ReversesEntryId = original.Id, CreatedAtUtc = now, PostedAtUtc = now, ConcurrencyStamp = Stamp() };
            foreach (var line in original.Lines.OrderBy(x => x.Sequence)) reversal.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = reversal.TenantId, CompanyId = reversal.CompanyId, JournalEntryId = reversalId, Sequence = line.Sequence, AccountId = line.AccountId, AccountCode = line.AccountCode, AccountName = line.AccountName, Description = line.Description, Debit = line.Credit, Credit = line.Debit, BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit });
            txDb.JournalEntries.Add(reversal);
            await Save(txDb, cancellationToken);
            outbox.Add(new JournalEntryPostedEvent(Guid.NewGuid(), clock.UtcNow, reversal.Id, reversal.Number, reversal.BusinessDate, reversal.CurrencyCode));
            await Audit("accounting.entry.reversed", reversal, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.journal_entry_id", original.Id.ToString());
            activity?.SetTag("erp.journal_entry_number", original.Number);
            activity?.SetTag("erp.reversal_id", reversalId.ToString());
            activity?.SetTag("erp.reversal_number", reversal.Number);

            AccountingLog.JournalEntryReversed(logger, original.Id, original.Number, GetCurrentUserId(), reversalId);
            var result = Dto(reversal, null);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public static void ValidateBalance(IEnumerable<(decimal Debit, decimal Credit)> lines)
    {
        var values = lines.ToArray();
        if (values.Length < 2 || values.Any(x => x.Debit < 0 || x.Credit < 0 || (x.Debit == 0) == (x.Credit == 0))) throw Error("lines", "At least two lines are required and each must contain either a positive debit or a positive credit.");
        if (Money(values.Sum(x => x.Debit)) != Money(values.Sum(x => x.Credit))) throw Error("lines", "Total debits must equal total credits.");
    }

    private static void ValidateRequest(JournalEntryRequest request)
    {
        if (request.BusinessDate == default) throw Error("businessDate", "Business date is required.");
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 500) throw Error("description", "Description is required and limited to 500 characters.");
        if (string.IsNullOrWhiteSpace(request.CurrencyCode) || request.CurrencyCode.Trim().Length != 3) throw Error("currencyCode", "A three-letter currency code is required.");
        if (request.ExchangeRate <= 0) throw Error("exchangeRate", "Exchange rate must be positive.");
        ValidateBalance((request.Lines ?? []).Select(x => (x.Debit, x.Credit)));
    }

    private static async Task EnsureOpen(AccountingDbContext txDb, DateOnly date, CancellationToken cancellationToken)
    {
        if (!await txDb.FiscalPeriods.AsNoTracking().AnyAsync(x => x.State == FiscalPeriodState.Open && x.StartsOn <= date && x.EndsOn >= date, cancellationToken))
            throw Error("businessDate", "The business date must be in an open fiscal period.");
    }

    private async Task LockReversalAsync(AccountingDbContext txDb, Guid journalEntryId, string key, CancellationToken cancellationToken)
    {
        var sourceLock = $"{Tenant():N}:{Company():N}:journal-reversal-source:{journalEntryId:N}";
        var keyLock = $"{Tenant():N}:{Company():N}:journal-reversal-key:{key}";
        await txDb.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({sourceLock}, 0))", cancellationToken);
        await txDb.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({keyLock}, 0))", cancellationToken);
    }

    private static Task<JournalEntry> Find(AccountingDbContext txDb, Guid id, CancellationToken cancellationToken) =>
        txDb.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            .ContinueWith(task => task.Result ?? throw new KeyNotFoundException(), cancellationToken, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static async Task<Dictionary<Guid, Guid>> ReversalMap(AccountingDbContext txDb, CancellationToken cancellationToken) =>
        await txDb.JournalEntries.AsNoTracking().Where(x => x.ReversesEntryId != null).ToDictionaryAsync(x => x.ReversesEntryId!.Value, x => x.Id, cancellationToken);

    private static async Task Save(AccountingDbContext txDb, CancellationToken cancellationToken)
    {
        try { await txDb.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new AccountingConcurrencyException(); }
        catch (DbUpdateException exception) when (exception.InnerException?.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw Error("idempotencyKey", "The operation key or entry number already exists.");
        }
    }

    private async Task Audit(string action, JournalEntry entry, CancellationToken cancellationToken)
    {
        audit.Append(new(action, nameof(JournalEntry), entry.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(entry, null))));
        await audit.FlushAsync(cancellationToken);
    }

    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required.");
    private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");

    private static decimal Money(decimal value) => decimal.Round(value, 4, MidpointRounding.ToEven);
    private static string Stamp() => Guid.NewGuid().ToString("N");
    private static string? CleanKey(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var key && key.Length <= 100 ? key : throw Error("idempotencyKey", "Operation key is limited to 100 characters.");
    private static string RequiredKey(string? value) => CleanKey(value) ?? throw Error("idempotencyKey", "Operation key is required.");
    private static void Check(string actual, string supplied) { if (!StringComparer.Ordinal.Equals(actual, supplied)) throw new AccountingConcurrencyException(); }
    private static AccountingValidationException Error(string key, string message) => new(new Dictionary<string, string[]> { { key, [message] } });

    private static JournalEntryDto Dto(JournalEntry entry, Guid? reversedBy) => new(entry.Id, entry.Number, entry.JournalId, entry.BusinessDate, entry.Description, entry.CurrencyCode, entry.ExchangeRate, entry.State, entry.ReversesEntryId, reversedBy, entry.CreatedAtUtc, entry.PostedAtUtc, entry.ConcurrencyStamp, entry.Lines.OrderBy(x => x.Sequence).Select(x => new JournalEntryLineDto(x.Id, x.Sequence, x.AccountId, x.AccountCode, x.AccountName, x.Description, x.Debit, x.Credit, x.BaseDebit, x.BaseCredit)).ToList());

    private static Guid GetCurrentUserId() => Guid.Empty; // Would need IHttpContextAccessor or claims principal
}