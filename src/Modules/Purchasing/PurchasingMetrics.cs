using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Purchasing;

/// <summary>
/// Metrics for Purchasing module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class PurchasingMetrics
{
    // Purchase Orders
    public static readonly Counter<long> PurchaseOrdersCreated = Meters.Purchasing.CreateCounter<long>("purchasing.order.created", description: "Number of purchase orders created");
    public static readonly Counter<long> PurchaseOrdersUpdated = Meters.Purchasing.CreateCounter<long>("purchasing.order.updated", description: "Number of purchase orders updated");
    public static readonly Counter<long> PurchaseOrdersStateChanged = Meters.Purchasing.CreateCounter<long>("purchasing.order.state_changed", description: "Number of purchase order state changes");
    public static readonly Counter<long> PurchaseOrdersArchived = Meters.Purchasing.CreateCounter<long>("purchasing.order.archived", description: "Number of purchase orders archived");
    public static readonly Counter<long> PurchaseOrdersReactivated = Meters.Purchasing.CreateCounter<long>("purchasing.order.reactivated", description: "Number of purchase orders reactivated");
    public static readonly Histogram<double> PurchaseOrderTotal = Meters.Purchasing.CreateHistogram<double>("purchasing.order.total", unit: "currency", description: "Total amount of purchase orders");

    // Supplier Contracts
    public static readonly Counter<long> SupplierContractsCreated = Meters.Purchasing.CreateCounter<long>("purchasing.supplier_contract.created", description: "Number of supplier contracts created");
    public static readonly Counter<long> SupplierContractsStateChanged = Meters.Purchasing.CreateCounter<long>("purchasing.supplier_contract.state_changed", description: "Number of supplier contract state changes");

    // Supplier Evaluations
    public static readonly Counter<long> SupplierEvaluationsCreated = Meters.Purchasing.CreateCounter<long>("purchasing.supplier_evaluation.created", description: "Number of supplier evaluations created");
    public static readonly Histogram<double> SupplierEvaluationOverallScore = Meters.Purchasing.CreateHistogram<double>("purchasing.supplier_evaluation.overall_score", unit: "score", description: "Overall supplier evaluation score");

    // Search
    public static readonly Counter<long> PurchaseOrdersSearchesExecuted = Meters.Purchasing.CreateCounter<long>("purchasing.orders.search_executed", description: "Number of purchase order searches executed");
    public static readonly Histogram<double> PurchaseOrdersSearchResults = Meters.Purchasing.CreateHistogram<double>("purchasing.orders.search_results", unit: "orders", description: "Number of purchase orders returned in search");
}