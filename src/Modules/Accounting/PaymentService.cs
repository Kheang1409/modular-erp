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

namespace Erp.Modules.Accounting;

public interface IPaymentService
{
    Task<IReadOnlyList<PaymentDto>> ListAsync(CancellationToken cancellationToken);
    Task<PaymentPage> SearchAsync(PaymentQuery query, CancellationToken cancellationToken);
    Task<PaymentDto> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<PaymentDto> CreateAsync(CreatePaymentRequest request, CancellationToken cancellationToken);
    Task<PaymentDto> PostAsync(Guid id, PostPaymentRequest request, CancellationToken cancellationToken);
    Task<PaymentDto> ReverseAsync(Guid id, ReversePaymentRequest request, CancellationToken cancellationToken);
}

public sealed class PaymentService(AccountingDbContext db, ITenantContext tenant, ICompanyContext company, IClock clock,
    IAuditLogWriter audit, IOutboxWriter outbox, IBusinessTransactionCoordinator transactions, ILogger<PaymentService> logger) : IPaymentService
{
    public async Task<IReadOnlyList<PaymentDto>> ListAsync(CancellationToken cancellationToken) => (await db.Payments.AsNoTracking().Include(x => x.Allocations).OrderByDescending(x => x.PaymentDate).ThenByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken)).Select(Dto).ToList();

    public async Task<PaymentPage> SearchAsync(PaymentQuery query, CancellationToken cancellationToken)
    {
        var q = db.Payments.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            q = q.Where(x => x.Number.Contains(search) || x.PartyName.Contains(search) || x.Reference.Contains(search));
        }

        if (query.State.HasValue)
            q = q.Where(x => x.State == query.State.Value);

        if (query.Direction.HasValue)
            q = q.Where(x => x.Direction == query.Direction.Value);

        if (query.PartyId.HasValue)
            q = q.Where(x => x.PartyId == query.PartyId.Value);

        if (query.FromDate.HasValue)
            q = q.Where(x => x.PaymentDate >= query.FromDate.Value);

        if (query.ToDate.HasValue)
            q = q.Where(x => x.PaymentDate <= query.ToDate.Value);

        var total = await q.LongCountAsync(cancellationToken);

        var sort = query.Sort?.ToLowerInvariant() ?? "paymentDate";
        var descending = query.Descending;
        q = (sort, descending) switch
        {
            ("paymentDate", true) => q.OrderByDescending(x => x.PaymentDate).ThenByDescending(x => x.CreatedAtUtc),
            ("paymentDate", false) => q.OrderBy(x => x.PaymentDate).ThenBy(x => x.CreatedAtUtc),
            ("createdAt", true) => q.OrderByDescending(x => x.CreatedAtUtc),
            ("createdAt", false) => q.OrderBy(x => x.CreatedAtUtc),
            ("number", true) => q.OrderByDescending(x => x.Number),
            ("number", false) => q.OrderBy(x => x.Number),
            ("partyName", true) => q.OrderByDescending(x => x.PartyName).ThenByDescending(x => x.CreatedAtUtc),
            ("partyName", false) => q.OrderBy(x => x.PartyName).ThenBy(x => x.CreatedAtUtc),
            ("amount", true) => q.OrderByDescending(x => x.Amount).ThenByDescending(x => x.CreatedAtUtc),
            ("amount", false) => q.OrderBy(x => x.Amount).ThenBy(x => x.CreatedAtUtc),
            _ => q.OrderByDescending(x => x.PaymentDate).ThenByDescending(x => x.CreatedAtUtc)
        };

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        // Apply Include after sorting/pagination to preserve IIncludableQueryable
        var payments = await q.Include(x => x.Allocations).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var items = payments.Select(Dto).ToList();

        return new PaymentPage(items, total, page, pageSize);
    }
    public async Task<PaymentDto> GetAsync(Guid id, CancellationToken cancellationToken) => Dto(await Find(db, id, cancellationToken));

    public async Task<PaymentDto> CreateAsync(CreatePaymentRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.payment.create", ActivityKind.Internal);
        try
        {
            Validate(request); var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
            var existing = await txDb.Payments.Include(x => x.Allocations).SingleOrDefaultAsync(x => x.IdempotencyKey == key, cancellationToken);
            if (existing is not null)
            {
                var replay = Dto(existing);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            var requests = request.Allocations ?? []; var duplicate = requests.GroupBy(x => x.DocumentId).FirstOrDefault(x => x.Count() > 1); if (duplicate is not null) throw Error("allocations", "Each document can be allocated only once per payment.");
            var allocations = new List<(Guid Id, string Number, decimal Open, decimal Amount)>();
            if (request.Direction == PaymentDirection.CustomerReceipt)
            {
                var ids = requests.Select(x => x.DocumentId).ToArray(); var documents = await txDb.CustomerInvoices.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
                foreach (var item in requests) { if (!documents.TryGetValue(item.DocumentId, out var document) || document.CustomerId != request.PartyId || !StringComparer.OrdinalIgnoreCase.Equals(document.CurrencyCode, request.CurrencyCode!.Trim()) || document.State is not (CustomerInvoiceState.Posted or CustomerInvoiceState.PartiallyPaid)) throw Error("allocations", "Every allocation must reference an open invoice for this customer and currency."); allocations.Add((document.Id, document.Number, document.Total - document.AmountPaid, item.Amount)); }
            }
            else
            {
                var ids = requests.Select(x => x.DocumentId).ToArray(); var documents = await txDb.SupplierBills.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
                foreach (var item in requests) { if (!documents.TryGetValue(item.DocumentId, out var document) || document.SupplierId != request.PartyId || !StringComparer.OrdinalIgnoreCase.Equals(document.CurrencyCode, request.CurrencyCode!.Trim()) || document.State is not (SupplierBillState.Posted or SupplierBillState.PartiallyPaid)) throw Error("allocations", "Every allocation must reference an open bill for this supplier and currency."); allocations.Add((document.Id, document.Number, document.Total - document.AmountPaid, item.Amount)); }
            }
            if (allocations.Any(x => x.Amount <= 0 || Money(x.Amount) > Money(x.Open)) || Money(allocations.Sum(x => x.Amount)) > Money(request.Amount)) throw Error("allocations", "Allocations must be positive, cannot exceed document balances, and cannot exceed the payment amount.");
            var now = clock.UtcNow; var id = Guid.NewGuid(); var payment = new Payment { Id = id, TenantId = Tenant(), CompanyId = Company(), Number = $"PAY-{now:yyyyMMdd}-{id.ToString("N")[..8].ToUpperInvariant()}", Direction = request.Direction, PartyId = request.PartyId, PartyName = request.PartyName!.Trim(), PaymentDate = request.PaymentDate, CurrencyCode = request.CurrencyCode!.Trim().ToUpperInvariant(), ExchangeRate = request.ExchangeRate, Amount = Money(request.Amount), Reference = request.Reference!.Trim(), State = PaymentState.Draft, IdempotencyKey = key, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() };
            foreach (var item in allocations) payment.Allocations.Add(new PaymentAllocation { Id = Guid.NewGuid(), TenantId = payment.TenantId, CompanyId = payment.CompanyId, PaymentId = id, CustomerInvoiceId = request.Direction == PaymentDirection.CustomerReceipt ? item.Id : null, SupplierBillId = request.Direction == PaymentDirection.SupplierPayment ? item.Id : null, DocumentNumber = item.Number, Amount = Money(item.Amount) });
            txDb.Payments.Add(payment); await Save(txDb, cancellationToken); await Audit("accounting.payment.created", payment, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.payment_id", payment.Id.ToString());
            activity?.SetTag("erp.payment_number", payment.Number);
            activity?.SetTag("erp.direction", payment.Direction.ToString());
            activity?.SetTag("erp.party_id", payment.PartyId.ToString());
            activity?.SetTag("erp.amount", payment.Amount);
            activity?.SetTag("erp.currency", payment.CurrencyCode);

            AccountingLog.PaymentCreated(logger, payment.Id, payment.Direction.ToString(), payment.Amount, payment.CurrencyCode, payment.PartyName, payment.PartyId);
            var result = Dto(payment);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<PaymentDto> PostAsync(Guid id, PostPaymentRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.payment.post", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
            var payment = await Find(txDb, id, cancellationToken);
            if (payment.State == PaymentState.Posted && payment.PostingKey == key)
            {
                var replay = Dto(payment);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            if (payment.State != PaymentState.Draft) throw Error("state", "Only draft payments can be posted."); Check(payment.ConcurrencyStamp, request.ConcurrencyStamp);
            await EnsureOpen(txDb, payment.PaymentDate, cancellationToken); var journal = await txDb.Journals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.JournalId && x.IsActive, cancellationToken) ?? throw Error("journalId", "An active journal is required.");
            var accounts = await txDb.Accounts.AsNoTracking().Where(x => x.Id == request.BankAccountId || x.Id == request.ControlAccountId).ToDictionaryAsync(x => x.Id, cancellationToken); if (accounts.Count != 2 || accounts.Values.Any(x => !x.IsActive || !x.AllowDirectPosting)) throw Error("accounts", "Distinct active direct-posting bank and control accounts are required.");
            var invoices = payment.Direction == PaymentDirection.CustomerReceipt ? await txDb.CustomerInvoices.Where(x => payment.Allocations.Select(a => a.CustomerInvoiceId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken) : [];
            var bills = payment.Direction == PaymentDirection.SupplierPayment ? await txDb.SupplierBills.Where(x => payment.Allocations.Select(a => a.SupplierBillId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken) : [];
            ApplyAllocations(payment, invoices, bills, false);
            var now = clock.UtcNow; var entryId = Guid.NewGuid(); var entry = new JournalEntry { Id = entryId, TenantId = payment.TenantId, CompanyId = payment.CompanyId, Number = $"JE-{now:yyyyMMdd}-{entryId.ToString("N")[..8].ToUpperInvariant()}", JournalId = journal.Id, BusinessDate = payment.PaymentDate, Description = $"{payment.Direction} {payment.Number}", CurrencyCode = payment.CurrencyCode, ExchangeRate = payment.ExchangeRate, State = JournalEntryState.Posted, IdempotencyKey = $"payment:{payment.Id}", PostingKey = key, CreatedAtUtc = now, PostedAtUtc = now, ConcurrencyStamp = Stamp() };
            if (payment.Direction == PaymentDirection.CustomerReceipt) { AddLine(entry, 1, accounts[request.BankAccountId], payment.Reference, payment.Amount, 0); AddLine(entry, 2, accounts[request.ControlAccountId], payment.PartyName, 0, payment.Amount); } else { AddLine(entry, 1, accounts[request.ControlAccountId], payment.PartyName, payment.Amount, 0); AddLine(entry, 2, accounts[request.BankAccountId], payment.Reference, 0, payment.Amount); }
            txDb.JournalEntries.Add(entry); payment.JournalEntryId = entry.Id; payment.PostingKey = key; payment.State = PaymentState.Posted; payment.UpdatedAtUtc = now; payment.ConcurrencyStamp = Stamp(); await Save(txDb, cancellationToken); outbox.Add(new PaymentPostedEvent(Guid.NewGuid(), now, payment.Id, payment.Number, payment.Direction, payment.PartyId, payment.CurrencyCode, payment.Amount)); outbox.Add(new JournalEntryPostedEvent(Guid.NewGuid(), now, entry.Id, entry.Number, entry.BusinessDate, entry.CurrencyCode)); await Audit("accounting.payment.posted", payment, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.payment_id", payment.Id.ToString());
            activity?.SetTag("erp.payment_number", payment.Number);
            activity?.SetTag("erp.journal_entry_id", entry.Id.ToString());

            AccountingLog.PaymentPosted(logger, payment.Id, GetCurrentUserId());
            AccountingMetrics.PaymentsVerified.Add(1, new KeyValuePair<string, object?>("method", "manual"), new KeyValuePair<string, object?>("result", "success"));
            var result = Dto(payment);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<PaymentDto> ReverseAsync(Guid id, ReversePaymentRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.payment.reverse", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
            var payment = await Find(txDb, id, cancellationToken);
            if (payment.State == PaymentState.Reversed && payment.ReversalKey == key)
            {
                var replay = Dto(payment);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            if (payment.State != PaymentState.Posted || payment.JournalEntryId is null) throw Error("state", "Only posted payments can be reversed."); await EnsureOpen(txDb, request.BusinessDate, cancellationToken);
            var original = await txDb.JournalEntries.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == payment.JournalEntryId, cancellationToken); var invoices = payment.Direction == PaymentDirection.CustomerReceipt ? await txDb.CustomerInvoices.Where(x => payment.Allocations.Select(a => a.CustomerInvoiceId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken) : []; var bills = payment.Direction == PaymentDirection.SupplierPayment ? await txDb.SupplierBills.Where(x => payment.Allocations.Select(a => a.SupplierBillId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken) : []; ApplyAllocations(payment, invoices, bills, true);
            var now = clock.UtcNow; var reversalId = Guid.NewGuid(); var reversal = new JournalEntry { Id = reversalId, TenantId = payment.TenantId, CompanyId = payment.CompanyId, Number = $"RV-{now:yyyyMMdd}-{reversalId.ToString("N")[..8].ToUpperInvariant()}", JournalId = original.JournalId, BusinessDate = request.BusinessDate, Description = $"Reversal of payment {payment.Number}", CurrencyCode = original.CurrencyCode, ExchangeRate = original.ExchangeRate, State = JournalEntryState.Posted, IdempotencyKey = $"payment-reversal:{payment.Id}", PostingKey = key, ReversesEntryId = original.Id, CreatedAtUtc = now, PostedAtUtc = now, ConcurrencyStamp = Stamp() }; foreach (var line in original.Lines.OrderBy(x => x.Sequence)) reversal.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = reversal.TenantId, CompanyId = reversal.CompanyId, JournalEntryId = reversal.Id, Sequence = line.Sequence, AccountId = line.AccountId, AccountCode = line.AccountCode, AccountName = line.AccountName, Description = line.Description, Debit = line.Credit, Credit = line.Debit, BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit });
            txDb.JournalEntries.Add(reversal); payment.ReversalJournalEntryId = reversal.Id; payment.ReversalKey = key; payment.State = PaymentState.Reversed; payment.UpdatedAtUtc = now; payment.ConcurrencyStamp = Stamp(); await Save(txDb, cancellationToken); outbox.Add(new PaymentReversedEvent(Guid.NewGuid(), now, payment.Id, payment.Number)); outbox.Add(new JournalEntryPostedEvent(Guid.NewGuid(), now, reversal.Id, reversal.Number, reversal.BusinessDate, reversal.CurrencyCode)); await Audit("accounting.payment.reversed", payment, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.payment_id", payment.Id.ToString());
            activity?.SetTag("erp.payment_number", payment.Number);
            activity?.SetTag("erp.reversal_id", reversal.Id.ToString());
            activity?.SetTag("erp.reversal_number", reversal.Number);

            AccountingLog.PaymentPosted(logger, payment.Id, GetCurrentUserId()); // Log reversal as a payment action
            var result = Dto(payment);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    private static void ApplyAllocations(Payment payment, Dictionary<Guid, CustomerInvoice> invoices, Dictionary<Guid, SupplierBill> bills, bool reverse) { foreach (var allocation in payment.Allocations) { if (allocation.CustomerInvoiceId is { } invoiceId) { if (!invoices.TryGetValue(invoiceId, out var invoice)) throw Error("allocations", "An allocated invoice is no longer available."); invoice.AmountPaid = Money(invoice.AmountPaid + (reverse ? -allocation.Amount : allocation.Amount)); if (invoice.AmountPaid < 0 || invoice.AmountPaid > invoice.Total) throw Error("allocations", "Invoice allocation exceeds its open balance."); invoice.State = invoice.AmountPaid == 0 ? CustomerInvoiceState.Posted : invoice.AmountPaid == invoice.Total ? CustomerInvoiceState.Paid : CustomerInvoiceState.PartiallyPaid; invoice.UpdatedAtUtc = DateTimeOffset.UtcNow; invoice.ConcurrencyStamp = Stamp(); } else if (allocation.SupplierBillId is { } billId) { if (!bills.TryGetValue(billId, out var bill)) throw Error("allocations", "An allocated bill is no longer available."); bill.AmountPaid = Money(bill.AmountPaid + (reverse ? -allocation.Amount : allocation.Amount)); if (bill.AmountPaid < 0 || bill.AmountPaid > bill.Total) throw Error("allocations", "Bill allocation exceeds its open balance."); bill.State = bill.AmountPaid == 0 ? SupplierBillState.Posted : bill.AmountPaid == bill.Total ? SupplierBillState.Paid : SupplierBillState.PartiallyPaid; bill.UpdatedAtUtc = DateTimeOffset.UtcNow; bill.ConcurrencyStamp = Stamp(); } } }
    private static void Validate(CreatePaymentRequest request) { if (request.PartyId == Guid.Empty) throw Error("partyId", "Customer or supplier is required."); if (string.IsNullOrWhiteSpace(request.PartyName) || request.PartyName.Length > 200) throw Error("partyName", "Party name is required and limited to 200 characters."); if (request.PaymentDate == default) throw Error("paymentDate", "Payment date is required."); if (string.IsNullOrWhiteSpace(request.CurrencyCode) || request.CurrencyCode.Trim().Length != 3) throw Error("currencyCode", "A three-letter currency code is required."); if (request.ExchangeRate <= 0 || request.Amount <= 0) throw Error("amount", "Amount and exchange rate must be positive."); if (string.IsNullOrWhiteSpace(request.Reference) || request.Reference.Length > 100) throw Error("reference", "Payment reference is required and limited to 100 characters."); }
    private static async Task EnsureOpen(AccountingDbContext txDb, DateOnly date, CancellationToken cancellationToken) { var open = await txDb.FiscalPeriods.AsNoTracking().AnyAsync(x => x.State == FiscalPeriodState.Open && x.StartsOn <= date && x.EndsOn >= date, cancellationToken); if (!open) throw Error("paymentDate", "Payment date must be in an open fiscal period."); }
    private static void AddLine(JournalEntry entry, int sequence, Account account, string description, decimal debit, decimal credit) => entry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = entry.TenantId, CompanyId = entry.CompanyId, JournalEntryId = entry.Id, Sequence = sequence, AccountId = account.Id, AccountCode = account.Code, AccountName = account.Name, Description = description, Debit = Money(debit), Credit = Money(credit), BaseDebit = Money(debit * entry.ExchangeRate), BaseCredit = Money(credit * entry.ExchangeRate) });
    private static async Task<Payment> Find(AccountingDbContext txDb, Guid id, CancellationToken cancellationToken) => await txDb.Payments.Include(x => x.Allocations).SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new KeyNotFoundException(); private static async Task Save(AccountingDbContext txDb, CancellationToken cancellationToken) { try { await txDb.SaveChangesAsync(cancellationToken); } catch (DbUpdateConcurrencyException) { throw new AccountingConcurrencyException(); } catch (DbUpdateException exception) when (exception.InnerException?.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) == true) { throw Error("idempotencyKey", "This operation key already exists."); } }
    private async Task Audit(string action, Payment payment, CancellationToken cancellationToken) { audit.Append(new(action, nameof(Payment), payment.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(payment)))); await audit.FlushAsync(cancellationToken); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required."); private static decimal Money(decimal value) => decimal.Round(value, 4, MidpointRounding.ToEven); private static string Stamp() => Guid.NewGuid().ToString("N"); private static string RequiredKey(string? value) { if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 100) throw Error("idempotencyKey", "A unique operation key up to 100 characters is required."); return value.Trim(); }
    private static void Check(string actual, string supplied) { if (!StringComparer.Ordinal.Equals(actual, supplied)) throw new AccountingConcurrencyException(); }
    private static AccountingValidationException Error(string key, string message) => new(new Dictionary<string, string[]> { { key, [message] } });
    private static PaymentDto Dto(Payment payment) { var allocated = Money(payment.Allocations.Sum(x => x.Amount)); return new(payment.Id, payment.Number, payment.Direction, payment.PartyId, payment.PartyName, payment.PaymentDate, payment.CurrencyCode, payment.ExchangeRate, payment.Amount, allocated, Money(payment.Amount - allocated), payment.Reference, payment.State, payment.JournalEntryId, payment.ReversalJournalEntryId, payment.CreatedAtUtc, payment.UpdatedAtUtc, payment.ConcurrencyStamp, payment.Allocations.Select(x => new PaymentAllocationDto(x.Id, x.CustomerInvoiceId ?? x.SupplierBillId!.Value, x.DocumentNumber, x.Amount)).ToList()); }

    private static Guid GetCurrentUserId() => Guid.Empty; // Would need IHttpContextAccessor or claims principal
}