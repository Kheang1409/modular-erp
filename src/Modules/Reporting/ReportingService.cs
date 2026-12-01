using System.Diagnostics;
using System.Globalization;
using Erp.Abstractions.Observability;
using Erp.Modules.Accounting.Contracts;
using Erp.Modules.Inventory.Contracts;
using Erp.Modules.Purchasing.Contracts;
using Erp.Modules.Sales.Contracts;
using Microsoft.Extensions.Logging;

#pragma warning disable CA1716, CA1725

namespace Erp.Modules.Reporting;

public sealed record ReportEnvelope<T>(DateTimeOffset GeneratedAtUtc, DateOnly? From, DateOnly? To, DateOnly? AsOf, T Data);
public interface IReportingService
{
    Task<ReportEnvelope<IReadOnlyList<SalesSummaryReportRow>>> SalesSummary(DateOnly from, DateOnly to, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<SalesByCustomerReportRow>>> SalesByCustomer(DateOnly from, DateOnly to, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<SalesByProductReportRow>>> SalesByProduct(DateOnly from, DateOnly to, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<PurchaseSummaryReportRow>>> PurchaseSummary(DateOnly from, DateOnly to, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<InventoryOnHandReportRow>>> InventoryOnHand(DateOnly asOf, CancellationToken token);
    Task<ReportEnvelope<InventoryMovementReportPage>> InventoryMovements(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> TrialBalance(DateOnly asOf, CancellationToken token);
    Task<ReportEnvelope<GeneralLedgerReportPage>> GeneralLedger(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> ProfitAndLoss(DateOnly from, DateOnly to, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> BalanceSheet(DateOnly asOf, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<AgingReportRow>>> ReceivablesAging(DateOnly asOf, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<AgingReportRow>>> PayablesAging(DateOnly asOf, CancellationToken token);
    Task<ReportEnvelope<IReadOnlyList<CashSummaryRow>>> CashSummary(DateOnly from, DateOnly to, CancellationToken token);
}
public sealed class ReportingService(ISalesReportingData sales, IPurchasingReportingData purchasing, IInventoryReportingData inventory, IAccountingReportingData accounting, TimeProvider time, ILogger<ReportingService> logger) : IReportingService
{
    private DateTimeOffset Now => time.GetUtcNow();

    public async Task<ReportEnvelope<IReadOnlyList<SalesSummaryReportRow>>> SalesSummary(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.SalesSummary", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "sales_summary");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await sales.SummaryAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<SalesSummaryReportRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.SalesSummaryGenerated(logger, from, to, data.Count);
        ReportingMetrics.SalesSummaryGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<SalesByCustomerReportRow>>> SalesByCustomer(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.SalesByCustomer", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "sales_by_customer");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await sales.ByCustomerAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<SalesByCustomerReportRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.SalesByCustomerGenerated(logger, from, to, data.Count);
        ReportingMetrics.SalesByCustomerGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<SalesByProductReportRow>>> SalesByProduct(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.SalesByProduct", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "sales_by_product");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await sales.ByProductAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<SalesByProductReportRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.SalesByProductGenerated(logger, from, to, data.Count);
        ReportingMetrics.SalesByProductGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<PurchaseSummaryReportRow>>> PurchaseSummary(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.PurchaseSummary", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "purchase_summary");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await purchasing.SummaryAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<PurchaseSummaryReportRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.PurchaseSummaryGenerated(logger, from, to, data.Count);
        ReportingMetrics.PurchaseSummaryGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<InventoryOnHandReportRow>>> InventoryOnHand(DateOnly asOf, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.InventoryOnHand", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "inventory_on_hand");
        activity?.SetTag("erp.date_as_of", asOf.ToString(CultureInfo.InvariantCulture));

        var data = await inventory.OnHandAsync(asOf, token);
        var result = new ReportEnvelope<IReadOnlyList<InventoryOnHandReportRow>>(Now, null, null, asOf, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.InventoryOnHandGenerated(logger, asOf, data.Count);
        ReportingMetrics.InventoryOnHandGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<InventoryMovementReportPage>> InventoryMovements(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.InventoryMovements", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "inventory_movements");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page", page.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page_size", pageSize.ToString(CultureInfo.InvariantCulture));

        var data = await inventory.MovementsAsync(from, to, page, pageSize, token);
        var result = new ReportEnvelope<InventoryMovementReportPage>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Items.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.InventoryMovementsGenerated(logger, from, to, page, pageSize, data.Items.Count);
        ReportingMetrics.InventoryMovementsGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Items.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> TrialBalance(DateOnly asOf, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.TrialBalance", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "trial_balance");
        activity?.SetTag("erp.date_as_of", asOf.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.TrialBalanceAsync(asOf, token);
        var result = new ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>(Now, null, null, asOf, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.TrialBalanceGenerated(logger, asOf, data.Count);
        ReportingMetrics.TrialBalanceGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<GeneralLedgerReportPage>> GeneralLedger(DateOnly from, DateOnly to, int page, int pageSize, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.GeneralLedger", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "general_ledger");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page", page.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.page_size", pageSize.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.GeneralLedgerAsync(from, to, page, pageSize, token);
        var result = new ReportEnvelope<GeneralLedgerReportPage>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Items.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.GeneralLedgerGenerated(logger, from, to, page, pageSize, data.Items.Count);
        ReportingMetrics.GeneralLedgerGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Items.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> ProfitAndLoss(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.ProfitAndLoss", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "profit_and_loss");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.ProfitAndLossAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.ProfitAndLossGenerated(logger, from, to, data.Count);
        ReportingMetrics.ProfitAndLossGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>> BalanceSheet(DateOnly asOf, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.BalanceSheet", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "balance_sheet");
        activity?.SetTag("erp.date_as_of", asOf.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.BalanceSheetAsync(asOf, token);
        var result = new ReportEnvelope<IReadOnlyList<FinancialAccountReportRow>>(Now, null, null, asOf, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.BalanceSheetGenerated(logger, asOf, data.Count);
        ReportingMetrics.BalanceSheetGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<AgingReportRow>>> ReceivablesAging(DateOnly asOf, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.ReceivablesAging", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "receivables_aging");
        activity?.SetTag("erp.date_as_of", asOf.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.ReceivablesAgingAsync(asOf, token);
        var result = new ReportEnvelope<IReadOnlyList<AgingReportRow>>(Now, null, null, asOf, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.ReceivablesAgingGenerated(logger, asOf, data.Count);
        ReportingMetrics.ReceivablesAgingGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<AgingReportRow>>> PayablesAging(DateOnly asOf, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.PayablesAging", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "payables_aging");
        activity?.SetTag("erp.date_as_of", asOf.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.PayablesAgingAsync(asOf, token);
        var result = new ReportEnvelope<IReadOnlyList<AgingReportRow>>(Now, null, null, asOf, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.PayablesAgingGenerated(logger, asOf, data.Count);
        ReportingMetrics.PayablesAgingGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }

    public async Task<ReportEnvelope<IReadOnlyList<CashSummaryRow>>> CashSummary(DateOnly from, DateOnly to, CancellationToken token)
    {
        using var activity = ActivitySources.Reporting.StartActivity("Reporting.CashSummary", ActivityKind.Internal);
        activity?.SetTag("erp.module", "reporting");
        activity?.SetTag("erp.operation", "cash_summary");
        activity?.SetTag("erp.date_from", from.ToString(CultureInfo.InvariantCulture));
        activity?.SetTag("erp.date_to", to.ToString(CultureInfo.InvariantCulture));

        var data = await accounting.CashSummaryAsync(from, to, token);
        var result = new ReportEnvelope<IReadOnlyList<CashSummaryRow>>(Now, from, to, null, data);

        activity?.SetTag("erp.row_count", data.Count.ToString(CultureInfo.InvariantCulture));
        ReportingLog.CashSummaryGenerated(logger, from, to, data.Count);
        ReportingMetrics.CashSummaryGenerated.Add(1);
        ReportingMetrics.ReportRowCount.Record(data.Count);

        return result;
    }
}
