using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Sequences;
using Erp.Abstractions.Observability;
using Erp.Modules.Contacts.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Erp.Modules.Sales;

public interface ISalesOrderService
{
    Task<SalesOrderPage> SearchAsync(SalesOrderQuery query, CancellationToken token);
    Task<SalesOrderDto?> GetAsync(Guid id, CancellationToken token);
    Task<SalesOrderDto> ConvertAsync(Guid quotationId, ConvertQuotationRequest request, CancellationToken token);
    Task<SalesOrderDto> TransitionAsync(Guid id, SalesOrderState target, string stamp, CancellationToken token);
}

public sealed class SalesOrderService(SalesDbContext database, ITenantContext tenant, ICompanyContext company,
    ICustomerDocumentDirectory customers, ISequenceService sequences, IClock clock, IAuditLogWriter audit,
    IOutboxWriter outbox, IHttpContextAccessor http, IBusinessTransactionCoordinator transactions,
    ILogger<SalesOrderService> logger) : ISalesOrderService
{
    public async Task<SalesOrderPage> SearchAsync(SalesOrderQuery query, CancellationToken token)
    {
        using var activity = ActivitySources.Sales.StartActivity("Sales.Orders.Search", ActivityKind.Internal);
        activity?.SetTag("erp.module", "sales");
        activity?.SetTag("erp.operation", "orders_search");
        activity?.SetTag("erp.page", query.Page.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page_size", query.PageSize.ToString(CultureInfo.InvariantCulture));
        if (query.Search is not null) activity?.SetTag("erp.search", query.Search);
        if (query.State is not null) activity?.SetTag("erp.state", query.State.ToString());

        if (query.Page < 1 || query.PageSize is < 1 or > 100 || query.Sort.ToLowerInvariant() is not ("updated" or "date" or "number" or "total")) throw Error("page", "Invalid paging or sorting parameters."); var source = database.SalesOrders.AsNoTracking().Include(x => x.Lines).AsQueryable(); if (query.State is not null) source = source.Where(x => x.State == query.State); if (!string.IsNullOrWhiteSpace(query.Search)) { var search = query.Search.Trim(); source = source.Where(x => EF.Functions.ILike(x.Number, $"%{search}%") || EF.Functions.ILike(x.CustomerName, $"%{search}%")); }
        source = (query.Sort.ToLowerInvariant(), query.Descending) switch { ("number", false) => source.OrderBy(x => x.Number), ("number", true) => source.OrderByDescending(x => x.Number), ("date", false) => source.OrderBy(x => x.OrderDate), ("date", true) => source.OrderByDescending(x => x.OrderDate), ("total", false) => source.OrderBy(x => x.Total), ("total", true) => source.OrderByDescending(x => x.Total), ("updated", false) => source.OrderBy(x => x.UpdatedAtUtc), _ => source.OrderByDescending(x => x.UpdatedAtUtc) }; var total = await source.CountAsync(token); var items = await source.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);

        activity?.SetTag("erp.total", total.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.result_count", items.Count.ToString(CultureInfo.InvariantCulture));

        SalesLog.SalesOrdersSearchExecuted(logger, query.Page, query.PageSize, total);
        SalesMetrics.SalesOrdersSearchesExecuted.Add(1);
        SalesMetrics.SalesOrdersSearchResults.Record(items.Count);

        return new(query.Page, query.PageSize, total, items.Select(Dto).ToList());
    }
    public async Task<SalesOrderDto?> GetAsync(Guid id, CancellationToken token)
    {
        using var activity = ActivitySources.Sales.StartActivity("Sales.Orders.Get", ActivityKind.Internal);
        activity?.SetTag("erp.module", "sales");
        activity?.SetTag("erp.operation", "orders_get");
        activity?.SetTag("erp.sales_order_id", id.ToString());

        var item = await database.SalesOrders.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, token);

        if (item is not null)
        {
            activity?.SetTag("erp.number", item.Number);
            activity?.SetTag("erp.state", item.State.ToString());
        }

        return item is { } o ? Dto(o) : null;
    }
    public async Task<SalesOrderDto> ConvertAsync(Guid quotationId, ConvertQuotationRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Sales.StartActivity("Sales.Orders.Convert", ActivityKind.Internal);
        activity?.SetTag("erp.module", "sales");
        activity?.SetTag("erp.operation", "orders_convert");
        activity?.SetTag("erp.quotation_id", quotationId.ToString());
        activity?.SetTag("erp.order_date", request.OrderDate.ToString(CultureInfo.InvariantCulture));

        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<SalesDbContext>();
        var quote = await txDb.Quotations.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == quotationId, token) ?? throw new KeyNotFoundException();
        if (!StringComparer.Ordinal.Equals(quote.ConcurrencyStamp, request.ConcurrencyStamp)) throw new SalesConcurrencyException();
        if (quote.State != QuotationState.Accepted) throw Error("state", "Only accepted quotations can become sales orders.");
        if (request.OrderDate == default) throw Error("orderDate", "Order date is required.");
        if (await txDb.SalesOrders.AnyAsync(x => x.SourceQuotationId == quotationId, token)) throw Error("quotationId", "This quotation already has a sales order.");
        var customer = await customers.FindAsync(quote.CustomerId, token);
        if (customer is null) throw Error("customerId", "Customer snapshot data is unavailable.");
        var now = clock.UtcNow;
        var order = new SalesOrder
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant(),
            CompanyId = Company(),
            SourceQuotationId = quote.Id,
            Number = await sequences.NextAsync(new("sales.order", "SO-{yyyy}-", 6, request.OrderDate), token),
            CustomerId = customer.Id,
            CustomerName = customer.DisplayName,
            CustomerTaxNumber = customer.TaxNumber,
            CurrencyCode = quote.CurrencyCode,
            BaseCurrencyCode = quote.BaseCurrencyCode,
            ExchangeRate = quote.ExchangeRate,
            OrderDate = request.OrderDate,
            State = SalesOrderState.Draft,
            Subtotal = quote.Subtotal,
            DiscountTotal = quote.DiscountTotal,
            TaxTotal = quote.TaxTotal,
            Total = quote.Total,
            Notes = quote.Notes,
            Terms = quote.Terms,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedBy = User(),
            UpdatedBy = User(),
            ConcurrencyStamp = Stamp()
        };
        Copy(customer.BillingAddress, order, true); Copy(customer.ShippingAddress, order, false);
        order.Lines = quote.Lines.OrderBy(x => x.Sequence).Select(x => new SalesOrderLine
        {
            Id = Guid.NewGuid(),
            TenantId = order.TenantId,
            CompanyId = order.CompanyId,
            SalesOrderId = order.Id,
            Sequence = x.Sequence,
            ProductId = x.ProductId,
            ProductSku = x.ProductSku,
            Description = x.Description,
            UnitCode = x.UnitCode,
            Quantity = x.Quantity,
            UnitPrice = x.UnitPrice,
            DiscountPercent = x.DiscountPercent,
            TaxPercent = x.TaxPercent,
            Subtotal = x.Subtotal,
            DiscountAmount = x.DiscountAmount,
            TaxAmount = x.TaxAmount,
            Total = x.Total
        }).ToList();
        txDb.SalesOrders.Add(order); await Save(txDb, token); await Audit("sales.order.created", order, token);
        var result = Dto(order);

        activity?.SetTag("erp.sales_order_id", order.Id.ToString());
        activity?.SetTag("erp.number", order.Number);
        activity?.SetTag("erp.total", order.Total.ToString(CultureInfo.InvariantCulture));

        var userId = User();
        SalesLog.SalesOrderCreated(logger, order.Id, order.Number, quotationId, customer.Id, order.Total);
        SalesMetrics.SalesOrdersCreated.Add(1);
        SalesMetrics.SalesOrderTotal.Record((double)order.Total);

        await transaction.CommitAsync(token);
        return result;
    }
    public async Task<SalesOrderDto> TransitionAsync(Guid id, SalesOrderState target, string stamp, CancellationToken token)
    {
        using var activity = ActivitySources.Sales.StartActivity("Sales.Orders.Transition", ActivityKind.Internal);
        activity?.SetTag("erp.module", "sales");
        activity?.SetTag("erp.operation", "orders_transition");
        activity?.SetTag("erp.sales_order_id", id.ToString());
        activity?.SetTag("erp.target_state", target.ToString());

        await using var transaction = await transactions.BeginAsync(database, token);
        var txDb = transaction.GetEnlistedContext<SalesDbContext>();
        var item = await txDb.SalesOrders.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new KeyNotFoundException(); if (!StringComparer.Ordinal.Equals(item.ConcurrencyStamp, stamp)) throw new SalesConcurrencyException(); var fromState = item.State; var allowed = (item.State, target) switch { (SalesOrderState.Draft, SalesOrderState.Confirmed) => true, (SalesOrderState.Draft or SalesOrderState.Confirmed, SalesOrderState.Cancelled) => true, _ => false }; if (!allowed) throw Error("state", $"Cannot move sales order from {item.State} to {target}."); item.State = target; item.UpdatedAtUtc = clock.UtcNow; item.UpdatedBy = User(); item.ConcurrencyStamp = Stamp(); await Save(txDb, token); if (target == SalesOrderState.Confirmed) outbox.Add(new SalesOrderConfirmedEvent(Guid.NewGuid(), clock.UtcNow, item.Id, item.Number, item.CustomerId, item.CurrencyCode, item.Total)); else outbox.Add(new SalesOrderCancelledEvent(Guid.NewGuid(), clock.UtcNow, item.Id, item.Number)); await Audit($"sales.order.{target.ToString().ToLowerInvariant()}", item, token);
        var result = Dto(item);

        activity?.SetTag("erp.from_state", fromState.ToString());
        activity?.SetTag("erp.to_state", target.ToString());

        var userId = User();
        SalesLog.SalesOrderStateChanged(logger, id, fromState.ToString(), target.ToString(), userId);
        SalesMetrics.SalesOrdersStateChanged.Add(1);

        await transaction.CommitAsync(token);
        return result;
    }
    private static void Copy(ContactAddressReference value, SalesOrder order, bool billing) { if (billing) { order.BillingLine1 = value.Line1; order.BillingLine2 = value.Line2; order.BillingCity = value.City; order.BillingStateOrProvince = value.StateOrProvince; order.BillingPostalCode = value.PostalCode; order.BillingCountryCode = value.CountryCode; } else { order.ShippingLine1 = value.Line1; order.ShippingLine2 = value.Line2; order.ShippingCity = value.City; order.ShippingStateOrProvince = value.StateOrProvince; order.ShippingPostalCode = value.PostalCode; order.ShippingCountryCode = value.CountryCode; } }
    private static async Task Save(SalesDbContext txDb, CancellationToken token) { try { await txDb.SaveChangesAsync(token); } catch (DbUpdateConcurrencyException) { throw new SalesConcurrencyException(); } catch (DbUpdateException) { throw Error("conflict", "The quotation was already converted or the order number conflicts."); } }
    private async Task Audit(string action, SalesOrder item, CancellationToken token) { audit.Append(new(action, "SalesOrder", item.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(item)))); await audit.FlushAsync(token); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required."); private Guid? User() => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null; private static string Stamp() => Guid.NewGuid().ToString("N"); private static SalesValidationException Error(string key, string message) => new(new Dictionary<string, string[]> { { key, [message] } });
    private static SalesOrderDto Dto(SalesOrder x) => new(x.Id, x.SourceQuotationId, x.Number, x.CustomerId, x.CustomerName, x.CustomerTaxNumber, new(x.BillingLine1, x.BillingLine2, x.BillingCity, x.BillingStateOrProvince, x.BillingPostalCode, x.BillingCountryCode), new(x.ShippingLine1, x.ShippingLine2, x.ShippingCity, x.ShippingStateOrProvince, x.ShippingPostalCode, x.ShippingCountryCode), x.CurrencyCode, x.BaseCurrencyCode, x.ExchangeRate, x.OrderDate, x.State, x.Subtotal, x.DiscountTotal, x.TaxTotal, x.Total, x.Notes, x.Terms, x.CreatedAtUtc, x.UpdatedAtUtc, x.ConcurrencyStamp, x.Lines.OrderBy(l => l.Sequence).Select(l => new SalesOrderLineDto(l.Id, l.Sequence, l.ProductId, l.ProductSku, l.Description, l.UnitCode, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxPercent, l.Subtotal, l.DiscountAmount, l.TaxAmount, l.Total)).ToList());
}