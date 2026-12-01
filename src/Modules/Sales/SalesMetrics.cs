using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Sales;

/// <summary>
/// Metrics for Sales module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class SalesMetrics
{
    // Quotations
    public static readonly Counter<long> QuotationsCreated = Meters.Sales.CreateCounter<long>("sales.quotation.created", description: "Number of quotations created");
    public static readonly Counter<long> QuotationsUpdated = Meters.Sales.CreateCounter<long>("sales.quotation.updated", description: "Number of quotations updated");
    public static readonly Counter<long> QuotationsStateChanged = Meters.Sales.CreateCounter<long>("sales.quotation.state_changed", description: "Number of quotation state changes");
    public static readonly Counter<long> QuotationsArchived = Meters.Sales.CreateCounter<long>("sales.quotation.archived", description: "Number of quotations archived");
    public static readonly Counter<long> QuotationsReactivated = Meters.Sales.CreateCounter<long>("sales.quotation.reactivated", description: "Number of quotations reactivated");
    public static readonly Histogram<double> QuotationTotal = Meters.Sales.CreateHistogram<double>("sales.quotation.total", unit: "currency", description: "Total amount of quotations");

    // Sales Orders
    public static readonly Counter<long> SalesOrdersCreated = Meters.Sales.CreateCounter<long>("sales.order.created", description: "Number of sales orders created");
    public static readonly Counter<long> SalesOrdersStateChanged = Meters.Sales.CreateCounter<long>("sales.order.state_changed", description: "Number of sales order state changes");
    public static readonly Histogram<double> SalesOrderTotal = Meters.Sales.CreateHistogram<double>("sales.order.total", unit: "currency", description: "Total amount of sales orders");

    // Search
    public static readonly Counter<long> QuotationsSearchesExecuted = Meters.Sales.CreateCounter<long>("sales.quotations.search_executed", description: "Number of quotation searches executed");
    public static readonly Histogram<double> QuotationsSearchResults = Meters.Sales.CreateHistogram<double>("sales.quotations.search_results", unit: "quotations", description: "Number of quotations returned in search");
    public static readonly Counter<long> SalesOrdersSearchesExecuted = Meters.Sales.CreateCounter<long>("sales.orders.search_executed", description: "Number of sales order searches executed");
    public static readonly Histogram<double> SalesOrdersSearchResults = Meters.Sales.CreateHistogram<double>("sales.orders.search_results", unit: "orders", description: "Number of sales orders returned in search");
}