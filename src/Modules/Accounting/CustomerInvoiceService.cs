using System.Diagnostics;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Observability;
using Erp.Modules.Sales.Contracts;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace Erp.Modules.Accounting;

public interface ICustomerInvoiceService
{
    Task<IReadOnlyList<CustomerInvoiceDto>> ListAsync(CancellationToken cancellationToken);
    Task<CustomerInvoicePage> SearchAsync(CustomerInvoiceQuery query, CancellationToken cancellationToken);
    Task<CustomerInvoiceDto> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<CustomerInvoiceDto> CreateFromSalesOrderAsync(CreateCustomerInvoiceRequest request, CancellationToken cancellationToken);
    Task<CustomerInvoiceDto> PostAsync(Guid id, PostCustomerInvoiceRequest request, CancellationToken cancellationToken);
    Task<CustomerInvoiceDto> CancelAsync(Guid id, AccountingActionRequest request, CancellationToken cancellationToken);
}

public sealed class CustomerInvoiceService(AccountingDbContext db, ISalesOrderDirectory salesOrders, ITenantContext tenant,
    ICompanyContext company, IClock clock, IAuditLogWriter audit, IOutboxWriter outbox,
    IBusinessTransactionCoordinator transactions, ILogger<CustomerInvoiceService> logger) : ICustomerInvoiceService
{
    public async Task<IReadOnlyList<CustomerInvoiceDto>> ListAsync(CancellationToken cancellationToken) =>
        (await db.CustomerInvoices.AsNoTracking().Include(x => x.Lines).OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken)).Select(Dto).ToList();

    public async Task<CustomerInvoicePage> SearchAsync(CustomerInvoiceQuery query, CancellationToken cancellationToken)
    {
        var q = db.CustomerInvoices.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            q = q.Where(x => x.Number.Contains(search) || x.CustomerName.Contains(search) || x.SalesOrderNumber.Contains(search));
        }

        if (query.State.HasValue)
            q = q.Where(x => x.State == query.State.Value);

        if (query.CustomerId.HasValue)
            q = q.Where(x => x.CustomerId == query.CustomerId.Value);

        if (query.FromDate.HasValue)
            q = q.Where(x => x.InvoiceDate >= query.FromDate.Value);

        if (query.ToDate.HasValue)
            q = q.Where(x => x.InvoiceDate <= query.ToDate.Value);

        var total = await q.LongCountAsync(cancellationToken);

        var sort = query.Sort?.ToLowerInvariant() ?? "invoiceDate";
        var descending = query.Descending;
        q = (sort, descending) switch
        {
            ("invoiceDate", true) => q.OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.CreatedAtUtc),
            ("invoiceDate", false) => q.OrderBy(x => x.InvoiceDate).ThenBy(x => x.CreatedAtUtc),
            ("dueDate", true) => q.OrderByDescending(x => x.DueDate).ThenByDescending(x => x.CreatedAtUtc),
            ("dueDate", false) => q.OrderBy(x => x.DueDate).ThenBy(x => x.CreatedAtUtc),
            ("total", true) => q.OrderByDescending(x => x.Total).ThenByDescending(x => x.CreatedAtUtc),
            ("total", false) => q.OrderBy(x => x.Total).ThenBy(x => x.CreatedAtUtc),
            ("customerName", true) => q.OrderByDescending(x => x.CustomerName).ThenByDescending(x => x.CreatedAtUtc),
            ("customerName", false) => q.OrderBy(x => x.CustomerName).ThenBy(x => x.CreatedAtUtc),
            ("createdAt", true) => q.OrderByDescending(x => x.CreatedAtUtc),
            ("createdAt", false) => q.OrderBy(x => x.CreatedAtUtc),
            _ => q.OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.CreatedAtUtc)
        };

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        // Apply Include after sorting/pagination to preserve IIncludableQueryable
        var invoices = await q.Include(x => x.Lines).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var items = invoices.Select(Dto).ToList();

        return new CustomerInvoicePage(items, total, page, pageSize);
    }

    public async Task<CustomerInvoiceDto> GetAsync(Guid id, CancellationToken cancellationToken) => Dto(await Find(db, id, cancellationToken));

    public async Task<CustomerInvoiceDto> CreateFromSalesOrderAsync(CreateCustomerInvoiceRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.invoice.create", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
            var existing = await txDb.CustomerInvoices.Include(x => x.Lines).SingleOrDefaultAsync(x => x.IdempotencyKey == key || x.SalesOrderId == request.SalesOrderId, cancellationToken);
            if (existing is not null)
            {
                var replay = Dto(existing);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }
            if (request.InvoiceDate == default || request.DueDate < request.InvoiceDate) throw Error("dueDate", "Due date must be on or after the invoice date.");
            var order = await salesOrders.FindAsync(request.SalesOrderId, cancellationToken) ?? throw Error("salesOrderId", "Sales order was not found.");
            if (order.State is not ("Confirmed" or "PartiallyFulfilled" or "Fulfilled")) throw Error("salesOrderId", "Only confirmed or fulfilled sales orders can be invoiced.");
            if (order.Lines.Count == 0) throw Error("salesOrderId", "The sales order has no invoiceable lines.");
            var now = clock.UtcNow;
            var invoiceId = Guid.NewGuid();
            var invoice = new CustomerInvoice { Id = invoiceId, TenantId = Tenant(), CompanyId = Company(), Number = $"INV-{now:yyyyMMdd}-{invoiceId.ToString("N")[..8].ToUpperInvariant()}", SalesOrderId = order.Id, SalesOrderNumber = order.Number, CustomerId = order.CustomerId, CustomerName = order.CustomerName, CustomerTaxNumber = order.CustomerTaxNumber, InvoiceDate = request.InvoiceDate, DueDate = request.DueDate, CurrencyCode = order.CurrencyCode, BaseCurrencyCode = order.BaseCurrencyCode, ExchangeRate = order.ExchangeRate, Subtotal = order.Subtotal, DiscountTotal = order.DiscountTotal, TaxTotal = order.TaxTotal, Total = order.Total, AmountPaid = 0, State = CustomerInvoiceState.Draft, IdempotencyKey = key, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() };
            var sequence = 0;
            foreach (var line in order.Lines) invoice.Lines.Add(new CustomerInvoiceLine { Id = Guid.NewGuid(), TenantId = invoice.TenantId, CompanyId = invoice.CompanyId, CustomerInvoiceId = invoiceId, Sequence = ++sequence, ProductId = line.ProductId, ProductSku = line.ProductSku, Description = line.Description, UnitCode = line.UnitCode, Quantity = line.Quantity, UnitPrice = line.UnitPrice, DiscountPercent = line.DiscountPercent, TaxPercent = line.TaxPercent, Subtotal = line.Subtotal, DiscountAmount = line.DiscountAmount, TaxAmount = line.TaxAmount, Total = line.Total });
            txDb.CustomerInvoices.Add(invoice);
            await Save(txDb, cancellationToken);
            await Audit("accounting.invoice.created", invoice, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.invoice_id", invoice.Id.ToString());
            activity?.SetTag("erp.invoice_number", invoice.Number);
            activity?.SetTag("erp.customer_id", invoice.CustomerId.ToString());
            activity?.SetTag("erp.sales_order_id", invoice.SalesOrderId.ToString());
            activity?.SetTag("erp.amount", invoice.Total);
            activity?.SetTag("erp.currency", invoice.CurrencyCode);

            AccountingLog.InvoiceCreated(logger, invoice.Id, invoice.CustomerId, invoice.CustomerName, invoice.Total, invoice.CurrencyCode);
            var result = Dto(invoice);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<CustomerInvoiceDto> PostAsync(Guid id, PostCustomerInvoiceRequest request, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Accounting.StartActivity("accounting.invoice.post", ActivityKind.Internal);
        try
        {
            var key = RequiredKey(request.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
            var invoice = await Find(txDb, id, cancellationToken);
            if (invoice.State != CustomerInvoiceState.Draft)
            {
                if (invoice.State is CustomerInvoiceState.Posted or CustomerInvoiceState.PartiallyPaid or CustomerInvoiceState.Paid)
                {
                    var replay = Dto(invoice);
                    await transaction.CommitAsync(cancellationToken);
                    return replay;
                }
                throw Error("state", "Only draft invoices can be posted.");
            }
            Check(invoice.ConcurrencyStamp, request.ConcurrencyStamp);
            if (!await txDb.FiscalPeriods.AsNoTracking().AnyAsync(x => x.State == FiscalPeriodState.Open && x.StartsOn <= invoice.InvoiceDate && x.EndsOn >= invoice.InvoiceDate, cancellationToken)) throw Error("invoiceDate", "Invoice date must be in an open fiscal period.");
            var journal = await txDb.Journals.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.JournalId && x.IsActive, cancellationToken) ?? throw Error("journalId", "An active journal is required.");
            var accountIds = new[] { request.ReceivableAccountId, request.RevenueAccountId, request.TaxPayableAccountId ?? Guid.Empty }.Where(x => x != Guid.Empty).Distinct().ToArray();
            var accounts = await txDb.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
            if (accounts.Count != accountIds.Length || accounts.Values.Any(x => !x.IsActive || !x.AllowDirectPosting)) throw Error("accounts", "Posting accounts must be active direct-posting accounts.");
            if (invoice.TaxTotal > 0 && request.TaxPayableAccountId is null) throw Error("taxPayableAccountId", "A tax payable account is required when the invoice includes tax.");
            var netRevenue = Money(invoice.Subtotal - invoice.DiscountTotal);
            if (Money(netRevenue + invoice.TaxTotal) != Money(invoice.Total)) throw Error("total", "Invoice totals are inconsistent and cannot be posted.");
            var now = clock.UtcNow;
            var entryId = Guid.NewGuid();
            var entry = new JournalEntry { Id = entryId, TenantId = invoice.TenantId, CompanyId = invoice.CompanyId, Number = $"JE-{now:yyyyMMdd}-{entryId.ToString("N")[..8].ToUpperInvariant()}", JournalId = journal.Id, BusinessDate = invoice.InvoiceDate, Description = $"Customer invoice {invoice.Number}", CurrencyCode = invoice.CurrencyCode, ExchangeRate = invoice.ExchangeRate, State = JournalEntryState.Posted, IdempotencyKey = $"invoice:{invoice.Id}", PostingKey = key, CreatedAtUtc = now, PostedAtUtc = now, ConcurrencyStamp = Stamp() };
            AddLine(entry, 1, accounts[request.ReceivableAccountId], invoice.CustomerName, invoice.Total, 0);
            AddLine(entry, 2, accounts[request.RevenueAccountId], $"Revenue for {invoice.Number}", 0, netRevenue);
            if (invoice.TaxTotal > 0) AddLine(entry, 3, accounts[request.TaxPayableAccountId!.Value], $"Tax for {invoice.Number}", 0, invoice.TaxTotal);
            GeneralLedgerService.ValidateBalance(entry.Lines.Select(x => (x.Debit, x.Credit)));
            txDb.JournalEntries.Add(entry);
            invoice.JournalEntryId = entry.Id;
            invoice.State = CustomerInvoiceState.Posted;
            invoice.UpdatedAtUtc = now;
            invoice.ConcurrencyStamp = Stamp();
            await Save(txDb, cancellationToken);
            outbox.Add(new CustomerInvoicePostedEvent(Guid.NewGuid(), now, invoice.Id, invoice.Number, invoice.CustomerId, invoice.CurrencyCode, invoice.Total));
            outbox.Add(new JournalEntryPostedEvent(Guid.NewGuid(), now, entry.Id, entry.Number, entry.BusinessDate, entry.CurrencyCode));
            await Audit("accounting.invoice.posted", invoice, cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.invoice_id", invoice.Id.ToString());
            activity?.SetTag("erp.invoice_number", invoice.Number);
            activity?.SetTag("erp.journal_entry_id", entry.Id.ToString());

            AccountingLog.InvoicePosted(logger, invoice.Id, GetCurrentUserId());

            AccountingMetrics.InvoicesProcessed.Add(1, new KeyValuePair<string, object?>("state", "posted"));
            var result = Dto(invoice);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<CustomerInvoiceDto> CancelAsync(Guid id, AccountingActionRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await transactions.BeginAsync(db, cancellationToken);
        var txDb = transaction.GetEnlistedContext<AccountingDbContext>();
        var invoice = await Find(txDb, id, cancellationToken);
        Check(invoice.ConcurrencyStamp, request.ConcurrencyStamp);
        if (invoice.State != CustomerInvoiceState.Draft) throw Error("state", "Only draft invoices can be cancelled; posted invoices require a credit or reversal.");
        invoice.State = CustomerInvoiceState.Cancelled; invoice.UpdatedAtUtc = clock.UtcNow; invoice.ConcurrencyStamp = Stamp();
        await Save(txDb, cancellationToken); await Audit("accounting.invoice.cancelled", invoice, cancellationToken);
        var result = Dto(invoice);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static void AddLine(JournalEntry entry, int sequence, Account account, string description, decimal debit, decimal credit) => entry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = entry.TenantId, CompanyId = entry.CompanyId, JournalEntryId = entry.Id, Sequence = sequence, AccountId = account.Id, AccountCode = account.Code, AccountName = account.Name, Description = description, Debit = Money(debit), Credit = Money(credit), BaseDebit = Money(debit * entry.ExchangeRate), BaseCredit = Money(credit * entry.ExchangeRate) });
    private static async Task<CustomerInvoice> Find(AccountingDbContext txDb, Guid id, CancellationToken cancellationToken) => await txDb.CustomerInvoices.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new KeyNotFoundException();
    private static async Task Save(AccountingDbContext txDb, CancellationToken cancellationToken) { try { await txDb.SaveChangesAsync(cancellationToken); } catch (DbUpdateConcurrencyException) { throw new AccountingConcurrencyException(); } catch (DbUpdateException exception) when (exception.InnerException?.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) == true) { throw Error("idempotencyKey", "This sales order or operation was already invoiced."); } }
    private async Task Audit(string action, CustomerInvoice invoice, CancellationToken cancellationToken) { audit.Append(new(action, nameof(CustomerInvoice), invoice.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(invoice)))); await audit.FlushAsync(cancellationToken); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");
    private static decimal Money(decimal value) => decimal.Round(value, 4, MidpointRounding.ToEven); private static string Stamp() => Guid.NewGuid().ToString("N"); private static string RequiredKey(string? value) { if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 100) throw Error("idempotencyKey", "A unique operation key up to 100 characters is required."); return value.Trim(); }
    private static void Check(string actual, string supplied) { if (!StringComparer.Ordinal.Equals(actual, supplied)) throw new AccountingConcurrencyException(); }
    private static AccountingValidationException Error(string key, string message) => new(new Dictionary<string, string[]> { { key, [message] } });
    private static CustomerInvoiceDto Dto(CustomerInvoice invoice) => new(invoice.Id, invoice.Number, invoice.SalesOrderId, invoice.SalesOrderNumber, invoice.CustomerId, invoice.CustomerName, invoice.CustomerTaxNumber, invoice.InvoiceDate, invoice.DueDate, invoice.CurrencyCode, invoice.BaseCurrencyCode, invoice.ExchangeRate, invoice.Subtotal, invoice.DiscountTotal, invoice.TaxTotal, invoice.Total, invoice.AmountPaid, Money(invoice.Total - invoice.AmountPaid), invoice.State, invoice.JournalEntryId, invoice.CreatedAtUtc, invoice.UpdatedAtUtc, invoice.ConcurrencyStamp, invoice.Lines.OrderBy(x => x.Sequence).Select(x => new CustomerInvoiceLineDto(x.Id, x.Sequence, x.ProductId, x.ProductSku, x.Description, x.UnitCode, x.Quantity, x.UnitPrice, x.DiscountPercent, x.TaxPercent, x.Subtotal, x.DiscountAmount, x.TaxAmount, x.Total)).ToList());

    private static Guid GetCurrentUserId() => Guid.Empty; // Would need IHttpContextAccessor or claims principal
}