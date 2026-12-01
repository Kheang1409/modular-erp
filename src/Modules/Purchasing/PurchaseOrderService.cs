using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Sequences;
using Erp.Abstractions.Observability;
using Erp.Modules.Contacts.Contracts;
using Erp.Modules.Products.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Erp.Modules.Purchasing;

public interface IPurchaseOrderService
{
    Task<PurchaseOrderPage> SearchAsync(PurchaseOrderQuery query, CancellationToken token);
    Task<PurchaseOrderDto?> GetAsync(Guid id, CancellationToken token);
    Task<PurchaseOrderDto> CreateAsync(PurchaseOrderRequest request, CancellationToken token);
    Task<PurchaseOrderDto> UpdateAsync(Guid id, PurchaseOrderRequest request, CancellationToken token);
    Task<PurchaseOrderDto> TransitionAsync(Guid id, PurchaseOrderState target, string stamp, CancellationToken token);
    Task<PurchaseOrderDto> SetArchivedAsync(Guid id, string stamp, bool archived, CancellationToken token);
}

public sealed class PurchaseOrderService(PurchasingDbContext database, ITenantContext tenant, ICompanyContext company,
    ISupplierDocumentDirectory suppliers, IPurchasingProductDirectory products, ICurrencyConfigurationService currencies,
    ISequenceService sequences, IClock clock, IAuditLogWriter audit, IOutboxWriter outbox, IHttpContextAccessor http,
    IBusinessTransactionCoordinator transactions, ILogger<PurchaseOrderService> logger) : IPurchaseOrderService
{
    public async Task<PurchaseOrderPage> SearchAsync(PurchaseOrderQuery query, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Orders.Search", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "orders_search");
        activity?.SetTag("erp.page", query.Page.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page_size", query.PageSize.ToString(CultureInfo.InvariantCulture));
        if (query.Search is not null) activity?.SetTag("erp.search", query.Search);
        if (query.State is not null) activity?.SetTag("erp.state", query.State.ToString());
        if (query.IncludeArchived) activity?.SetTag("erp.include_archived", "true");

        if (query.Page < 1 || query.PageSize is < 1 or > 100 || query.Sort.ToLowerInvariant() is not ("updated" or "date" or "number" or "total")) throw Error("page", "Invalid paging or sorting parameters.");
        var s = database.PurchaseOrders.AsNoTracking().Include(x => x.Lines).AsQueryable();
        if (!query.IncludeArchived) s = s.Where(x => !x.IsArchived);
        if (query.State is not null) s = s.Where(x => x.State == query.State);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            s = s.Where(x => EF.Functions.ILike(x.Number, $"%{term}%") || EF.Functions.ILike(x.SupplierName, $"%{term}%"));
        }
        s = (query.Sort.ToLowerInvariant(), query.Descending) switch
        {
            ("number", false) => s.OrderBy(x => x.Number),
            ("number", true) => s.OrderByDescending(x => x.Number),
            ("date", false) => s.OrderBy(x => x.OrderDate),
            ("date", true) => s.OrderByDescending(x => x.OrderDate),
            ("total", false) => s.OrderBy(x => x.Total),
            ("total", true) => s.OrderByDescending(x => x.Total),
            ("updated", false) => s.OrderBy(x => x.UpdatedAtUtc),
            _ => s.OrderByDescending(x => x.UpdatedAtUtc)
        };
        var total = await s.CountAsync(token);
        var items = await s.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);

        activity?.SetTag("erp.total", total.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.result_count", items.Count.ToString(CultureInfo.InvariantCulture));

        PurchasingLog.PurchaseOrdersSearchExecuted(logger, query.Page, query.PageSize, total);
        PurchasingMetrics.PurchaseOrdersSearchesExecuted.Add(1);
        PurchasingMetrics.PurchaseOrdersSearchResults.Record(items.Count);

        return new(query.Page, query.PageSize, total, items.Select(Dto).ToList());
    }

    public async Task<PurchaseOrderDto?> GetAsync(Guid id, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Orders.Get", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "orders_get");
        activity?.SetTag("erp.purchase_order_id", id.ToString());

        var x = await database.PurchaseOrders.AsNoTracking().Include(l => l.Lines).SingleOrDefaultAsync(x => x.Id == id, token);

        if (x is not null)
        {
            activity?.SetTag("erp.number", x.Number);
            activity?.SetTag("erp.state", x.State.ToString());
        }

        return x is { } o ? Dto(o) : null;
    }

    public async Task<PurchaseOrderDto> CreateAsync(PurchaseOrderRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Orders.Create", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "orders_create");
        activity?.SetTag("erp.supplier_id", request.SupplierId.ToString());
        activity?.SetTag("erp.order_date", request.OrderDate.ToString(CultureInfo.InvariantCulture));

        Validate(request, false);
        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var supplier = await Supplier(request.SupplierId, token);
        var currency = await Currency(request.CurrencyCode, request.OrderDate, token);
        var now = clock.UtcNow;
        var x = new PurchaseOrder
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant(),
            CompanyId = Company(),
            Number = await sequences.NextAsync(new("purchasing.order", "PO-{yyyy}-", 6, request.OrderDate), token),
            SupplierId = supplier.Id,
            SupplierName = supplier.DisplayName,
            SupplierTaxNumber = supplier.TaxNumber,
            CurrencyCode = currency.code,
            BaseCurrencyCode = currency.baseCode,
            ExchangeRate = currency.rate,
            OrderDate = request.OrderDate,
            ExpectedDeliveryDate = request.ExpectedDeliveryDate,
            State = PurchaseOrderState.Draft,
            Notes = Clean(request.Notes),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedBy = User(),
            UpdatedBy = User(),
            ConcurrencyStamp = Stamp()
        };
        Copy(supplier.BillingAddress, x);
        x.Lines = await Lines(x, request.Lines, token);
        Calculate(x);
        txDb.PurchaseOrders.Add(x);
        await Save(txDb, token);
        await Audit("purchasing.purchase_order.created", x, token);
        var result = Dto(x);

        activity?.SetTag("erp.purchase_order_id", x.Id.ToString());
        activity?.SetTag("erp.number", x.Number);
        activity?.SetTag("erp.total", x.Total.ToString(CultureInfo.InvariantCulture));

        var userId = User();
        PurchasingLog.PurchaseOrderCreated(logger, x.Id, x.Number, supplier.Id, x.Total);
        PurchasingMetrics.PurchaseOrdersCreated.Add(1);
        PurchasingMetrics.PurchaseOrderTotal.Record((double)x.Total);

        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<PurchaseOrderDto> UpdateAsync(Guid id, PurchaseOrderRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Orders.Update", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "orders_update");
        activity?.SetTag("erp.purchase_order_id", id.ToString());

        Validate(request, true);
        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var x = await Find(txDb, id, token);
        Check(x, request.ConcurrencyStamp!);
        if (x.State != PurchaseOrderState.Draft) throw Error("state", "Only draft purchase orders can be edited.");
        var supplier = await Supplier(request.SupplierId, token);
        var currency = await Currency(request.CurrencyCode, request.OrderDate, token);
        txDb.PurchaseOrderLines.RemoveRange(x.Lines);
        x.SupplierId = supplier.Id;
        x.SupplierName = supplier.DisplayName;
        x.SupplierTaxNumber = supplier.TaxNumber;
        Copy(supplier.BillingAddress, x);
        x.CurrencyCode = currency.code;
        x.BaseCurrencyCode = currency.baseCode;
        x.ExchangeRate = currency.rate;
        x.OrderDate = request.OrderDate;
        x.ExpectedDeliveryDate = request.ExpectedDeliveryDate;
        x.Notes = Clean(request.Notes);
        x.Lines = await Lines(x, request.Lines, token);
        txDb.PurchaseOrderLines.AddRange(x.Lines);
        Calculate(x);
        Touch(x);
        await Save(txDb, token);
        await Audit("purchasing.purchase_order.updated", x, token);
        var result = Dto(x);

        var userId = User();
        PurchasingLog.PurchaseOrderUpdated(logger, id, x.Number, userId);
        PurchasingMetrics.PurchaseOrdersUpdated.Add(1);

        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<PurchaseOrderDto> TransitionAsync(Guid id, PurchaseOrderState target, string stamp, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity("Purchasing.Orders.Transition", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", "orders_transition");
        activity?.SetTag("erp.purchase_order_id", id.ToString());
        activity?.SetTag("erp.target_state", target.ToString());

        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var x = await Find(txDb, id, token);
        Check(x, stamp);
        var allowed = (x.State, target) switch
        {
            (PurchaseOrderState.Draft, PurchaseOrderState.Sent) => true,
            (PurchaseOrderState.Draft or PurchaseOrderState.Sent, PurchaseOrderState.Confirmed) => true,
            (PurchaseOrderState.Draft or PurchaseOrderState.Sent or PurchaseOrderState.Confirmed, PurchaseOrderState.Cancelled) => true,
            _ => false
        };
        if (!allowed) throw Error("state", $"Cannot move purchase order from {x.State} to {target}.");
        var fromState = x.State;
        x.State = target;
        Touch(x);
        await Save(txDb, token);
        if (target == PurchaseOrderState.Confirmed)
        {
            outbox.Add(new PurchaseOrderConfirmedEvent(Guid.NewGuid(), clock.UtcNow, x.Id, x.Number, x.SupplierId, x.CurrencyCode, x.Total));
            outbox.Add(new GoodsReceiptRequestedEvent(Guid.NewGuid(), clock.UtcNow, x.Id, x.Number));
        }
        if (target == PurchaseOrderState.Cancelled) outbox.Add(new PurchaseOrderCancelledEvent(Guid.NewGuid(), clock.UtcNow, x.Id, x.Number));
        await Audit($"purchasing.purchase_order.{target.ToString().ToLowerInvariant()}", x, token);
        var result = Dto(x);

        activity?.SetTag("erp.from_state", fromState.ToString());
        activity?.SetTag("erp.to_state", target.ToString());

        var userId = User();
        PurchasingLog.PurchaseOrderStateChanged(logger, id, fromState.ToString(), target.ToString(), userId);
        PurchasingMetrics.PurchaseOrdersStateChanged.Add(1);

        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<PurchaseOrderDto> SetArchivedAsync(Guid id, string stamp, bool archived, CancellationToken token)
    {
        using var activity = ActivitySources.Purchasing.StartActivity(archived ? "Purchasing.Orders.Archive" : "Purchasing.Orders.Reactivate", ActivityKind.Internal);
        activity?.SetTag("erp.module", "purchasing");
        activity?.SetTag("erp.operation", archived ? "orders_archive" : "orders_reactivate");
        activity?.SetTag("erp.purchase_order_id", id.ToString());

        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<PurchasingDbContext>();
        var x = await Find(txDb, id, token);
        Check(x, stamp);
        if (archived && x.State != PurchaseOrderState.Cancelled && x.State != PurchaseOrderState.Received) throw Error("state", "Only cancelled or received purchase orders can be archived.");
        x.IsArchived = archived;
        Touch(x);
        await Save(txDb, token);
        await Audit(archived ? "purchasing.purchase_order.archived" : "purchasing.purchase_order.reactivated", x, token);
        var result = Dto(x);

        var userId = User();
        if (archived)
        {
            PurchasingLog.PurchaseOrderArchived(logger, id, userId);
            PurchasingMetrics.PurchaseOrdersArchived.Add(1);
        }
        else
        {
            PurchasingLog.PurchaseOrderReactivated(logger, id, userId);
            PurchasingMetrics.PurchaseOrdersReactivated.Add(1);
        }

        await transaction.CommitAsync(token);
        return result;
    }

    internal static (decimal subtotal, decimal discount, decimal tax, decimal total) CalculateLine(decimal quantity, decimal price, decimal discountPercent, decimal taxPercent)
    {
        if (quantity <= 0 || price < 0 || discountPercent is < 0 or > 100 || taxPercent is < 0 or > 100) throw Error("lines", "Invalid line values.");
        var subtotal = Round(quantity * price);
        var discount = Round(subtotal * discountPercent / 100m);
        var tax = Round((subtotal - discount) * taxPercent / 100m);
        return (subtotal, discount, tax, Round(subtotal - discount + tax));
    }

    private async Task<List<PurchaseOrderLine>> Lines(PurchaseOrder o, IReadOnlyList<PurchaseOrderLineRequest> requests, CancellationToken t)
    {
        var ids = requests.Select(x => x.ProductId).Distinct().ToArray();
        var refs = new Dictionary<Guid, PurchasingProductReference>();
        foreach (var batch in ids.Chunk(100))
        {
            var batchReferences = await products.FindAsync(batch, t);
            foreach (var reference in batchReferences) refs[reference.Key] = reference.Value;
        }
        var lines = new List<PurchaseOrderLine>();
        var seq = 0;
        foreach (var r in requests)
        {
            if (!refs.TryGetValue(r.ProductId, out var p) || p.IsArchived) throw Error("lines", "Every product must be active in the current company.");
            if (!StringComparer.OrdinalIgnoreCase.Equals(p.CurrencyCode, o.CurrencyCode) && r.UnitPrice is null) throw Error("lines", "A unit price is required for a different product currency.");
            var price = r.UnitPrice ?? p.Cost;
            var v = CalculateLine(r.Quantity, price, r.DiscountPercent, r.TaxPercent);
            lines.Add(new()
            {
                Id = Guid.NewGuid(),
                TenantId = o.TenantId,
                CompanyId = o.CompanyId,
                PurchaseOrderId = o.Id,
                Sequence = ++seq,
                ProductId = p.Id,
                ProductSku = p.Sku,
                Description = string.IsNullOrWhiteSpace(r.Description) ? p.Name : r.Description.Trim(),
                UnitCode = p.PurchaseUnitCode,
                Quantity = r.Quantity,
                UnitPrice = price,
                DiscountPercent = r.DiscountPercent,
                TaxPercent = r.TaxPercent,
                Subtotal = v.subtotal,
                DiscountAmount = v.discount,
                TaxAmount = v.tax,
                Total = v.total
            });
        }
        return lines;
    }

    private static void Calculate(PurchaseOrder x)
    {
        x.Subtotal = Round(x.Lines.Sum(l => l.Subtotal));
        x.DiscountTotal = Round(x.Lines.Sum(l => l.DiscountAmount));
        x.TaxTotal = Round(x.Lines.Sum(l => l.TaxAmount));
        x.Total = Round(x.Lines.Sum(l => l.Total));
    }

    private async Task<CustomerDocumentReference> Supplier(Guid id, CancellationToken t)
    {
        var x = await suppliers.FindAsync(id, t);
        if (x is null || x.IsArchived) throw Error("supplierId", "An active supplier in the current company is required.");
        return x;
    }

    private async Task<(string code, string baseCode, decimal rate)> Currency(string? requested, DateOnly date, CancellationToken t)
    {
        var c = await currencies.GetAsync(t);
        var code = string.IsNullOrWhiteSpace(requested) ? c.BaseCurrencyCode : requested.Trim().ToUpperInvariant();
        if (!c.Currencies.Any(x => x.IsActive && x.Code == code)) throw Error("currencyCode", "An active currency is required.");
        if (code == c.BaseCurrencyCode) return (code, c.BaseCurrencyCode, 1m);
        var rate = c.ExchangeRates.Where(x => x.FromCurrencyCode == code && x.ToCurrencyCode == c.BaseCurrencyCode && x.EffectiveDate <= date).MaxBy(x => x.EffectiveDate) ?? throw Error("currencyCode", "No effective exchange rate exists.");
        return (code, c.BaseCurrencyCode, rate.Rate);
    }

    private static void Validate(PurchaseOrderRequest r, bool stamp)
    {
        var e = new Dictionary<string, string[]>();
        if (r.SupplierId == Guid.Empty) e["supplierId"] = ["Supplier is required."];
        if (r.OrderDate == default) e["orderDate"] = ["Order date is required."];
        if (r.ExpectedDeliveryDate < r.OrderDate) e["expectedDeliveryDate"] = ["Expected delivery cannot precede order date."];
        if (r.Lines is null || r.Lines.Count is < 1 or > 500) e["lines"] = ["Between 1 and 500 lines is required."];
        if (r.Notes?.Length > 4000) e["notes"] = ["Notes cannot exceed 4,000 characters."];
        if (stamp && string.IsNullOrWhiteSpace(r.ConcurrencyStamp)) e["concurrencyStamp"] = ["Concurrency stamp is required."];
        if (e.Count > 0) throw new PurchasingValidationException(e);
    }

    private static async Task<PurchaseOrder> Find(PurchasingDbContext txDb, Guid id, CancellationToken t) => await txDb.PurchaseOrders.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, t) ?? throw new KeyNotFoundException();

    private static void Check(PurchaseOrder x, string stamp)
    {
        if (!StringComparer.Ordinal.Equals(x.ConcurrencyStamp, stamp)) throw new PurchasingConcurrencyException();
    }

    private void Touch(PurchaseOrder x)
    {
        x.UpdatedAtUtc = clock.UtcNow;
        x.UpdatedBy = User();
        x.ConcurrencyStamp = Stamp();
    }

    private static async Task Save(PurchasingDbContext txDb, CancellationToken t)
    {
        try { await txDb.SaveChangesAsync(t); }
        catch (DbUpdateConcurrencyException) { throw new PurchasingConcurrencyException(); }
    }

    private async Task Audit(string action, PurchaseOrder x, CancellationToken t)
    {
        audit.Append(new(action, "PurchaseOrder", x.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(x))));
        await audit.FlushAsync(t);
    }

    private static void Copy(ContactAddressReference a, PurchaseOrder x)
    {
        x.AddressLine1 = a.Line1;
        x.AddressLine2 = a.Line2;
        x.City = a.City;
        x.StateOrProvince = a.StateOrProvince;
        x.PostalCode = a.PostalCode;
        x.CountryCode = a.CountryCode;
    }

    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required.");
    private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");
    private Guid? User() => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private static string Stamp() => Guid.NewGuid().ToString("N");
    private static string? Clean(string? x) => string.IsNullOrWhiteSpace(x) ? null : x.Trim();
    private static decimal Round(decimal x) => decimal.Round(x, 4, MidpointRounding.AwayFromZero);
    private static PurchasingValidationException Error(string key, string msg) => new(new Dictionary<string, string[]> { { key, [msg] } });

    private static PurchaseOrderDto Dto(PurchaseOrder x) => new(
        x.Id, x.Number, x.SupplierId, x.SupplierName, x.SupplierTaxNumber,
        new(x.AddressLine1, x.AddressLine2, x.City, x.StateOrProvince, x.PostalCode, x.CountryCode),
        x.CurrencyCode, x.BaseCurrencyCode, x.ExchangeRate, x.OrderDate, x.ExpectedDeliveryDate, x.State,
        x.Subtotal, x.DiscountTotal, x.TaxTotal, x.Total, x.Notes, x.IsArchived,
        x.CreatedAtUtc, x.UpdatedAtUtc, x.ConcurrencyStamp,
        x.Lines.OrderBy(l => l.Sequence).Select(l => new PurchaseOrderLineDto(l.Id, l.Sequence, l.ProductId, l.ProductSku, l.Description, l.UnitCode, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxPercent, l.Subtotal, l.DiscountAmount, l.TaxAmount, l.Total)).ToList());
}