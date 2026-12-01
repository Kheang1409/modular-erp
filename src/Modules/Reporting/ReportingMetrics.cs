using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Reporting;

/// <summary>
/// Metrics for Reporting module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class ReportingMetrics
{
    // Sales Reports
    public static readonly Counter<long> SalesSummaryGenerated = Meters.Reporting.CreateCounter<long>("reporting.sales_summary.generated", description: "Number of sales summary reports generated");
    public static readonly Counter<long> SalesByCustomerGenerated = Meters.Reporting.CreateCounter<long>("reporting.sales_by_customer.generated", description: "Number of sales by customer reports generated");
    public static readonly Counter<long> SalesByProductGenerated = Meters.Reporting.CreateCounter<long>("reporting.sales_by_product.generated", description: "Number of sales by product reports generated");

    // Purchase Reports
    public static readonly Counter<long> PurchaseSummaryGenerated = Meters.Reporting.CreateCounter<long>("reporting.purchase_summary.generated", description: "Number of purchase summary reports generated");

    // Inventory Reports
    public static readonly Counter<long> InventoryOnHandGenerated = Meters.Reporting.CreateCounter<long>("reporting.inventory_on_hand.generated", description: "Number of inventory on hand reports generated");
    public static readonly Counter<long> InventoryMovementsGenerated = Meters.Reporting.CreateCounter<long>("reporting.inventory_movements.generated", description: "Number of inventory movements reports generated");

    // Financial Reports
    public static readonly Counter<long> TrialBalanceGenerated = Meters.Reporting.CreateCounter<long>("reporting.trial_balance.generated", description: "Number of trial balance reports generated");
    public static readonly Counter<long> GeneralLedgerGenerated = Meters.Reporting.CreateCounter<long>("reporting.general_ledger.generated", description: "Number of general ledger reports generated");
    public static readonly Counter<long> ProfitAndLossGenerated = Meters.Reporting.CreateCounter<long>("reporting.profit_and_loss.generated", description: "Number of profit and loss reports generated");
    public static readonly Counter<long> BalanceSheetGenerated = Meters.Reporting.CreateCounter<long>("reporting.balance_sheet.generated", description: "Number of balance sheet reports generated");
    public static readonly Counter<long> ReceivablesAgingGenerated = Meters.Reporting.CreateCounter<long>("reporting.receivables_aging.generated", description: "Number of receivables aging reports generated");
    public static readonly Counter<long> PayablesAgingGenerated = Meters.Reporting.CreateCounter<long>("reporting.payables_aging.generated", description: "Number of payables aging reports generated");
    public static readonly Counter<long> CashSummaryGenerated = Meters.Reporting.CreateCounter<long>("reporting.cash_summary.generated", description: "Number of cash summary reports generated");

    // Report Row Counts (Histograms)
    public static readonly Histogram<double> ReportRowCount = Meters.Reporting.CreateHistogram<double>("reporting.row_count", unit: "rows", description: "Number of rows in generated reports");
}