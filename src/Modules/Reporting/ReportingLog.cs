using Microsoft.Extensions.Logging;

namespace Erp.Modules.Reporting;

/// <summary>
/// Structured logging for Reporting module using LoggerMessage pattern.
/// Event IDs: 7200-7299 reserved for Reporting module.
/// </summary>
internal static partial class ReportingLog
{
    // Sales Reports
    [LoggerMessage(7200, LogLevel.Information, "Sales summary report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void SalesSummaryGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    [LoggerMessage(7201, LogLevel.Information, "Sales by customer report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void SalesByCustomerGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    [LoggerMessage(7202, LogLevel.Information, "Sales by product report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void SalesByProductGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    // Purchase Reports
    [LoggerMessage(7210, LogLevel.Information, "Purchase summary report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void PurchaseSummaryGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    // Inventory Reports
    [LoggerMessage(7220, LogLevel.Information, "Inventory on hand report generated: asOf={AsOf} rowCount={RowCount}")]
    public static partial void InventoryOnHandGenerated(ILogger logger, DateOnly asOf, int rowCount);

    [LoggerMessage(7221, LogLevel.Information, "Inventory movements report generated: from={From} to={To} page={Page} pageSize={PageSize} rowCount={RowCount}")]
    public static partial void InventoryMovementsGenerated(ILogger logger, DateOnly from, DateOnly to, int page, int pageSize, int rowCount);

    // Financial Reports
    [LoggerMessage(7230, LogLevel.Information, "Trial balance report generated: asOf={AsOf} rowCount={RowCount}")]
    public static partial void TrialBalanceGenerated(ILogger logger, DateOnly asOf, int rowCount);

    [LoggerMessage(7231, LogLevel.Information, "General ledger report generated: from={From} to={To} page={Page} pageSize={PageSize} rowCount={RowCount}")]
    public static partial void GeneralLedgerGenerated(ILogger logger, DateOnly from, DateOnly to, int page, int pageSize, int rowCount);

    [LoggerMessage(7232, LogLevel.Information, "Profit and loss report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void ProfitAndLossGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    [LoggerMessage(7233, LogLevel.Information, "Balance sheet report generated: asOf={AsOf} rowCount={RowCount}")]
    public static partial void BalanceSheetGenerated(ILogger logger, DateOnly asOf, int rowCount);

    [LoggerMessage(7234, LogLevel.Information, "Receivables aging report generated: asOf={AsOf} rowCount={RowCount}")]
    public static partial void ReceivablesAgingGenerated(ILogger logger, DateOnly asOf, int rowCount);

    [LoggerMessage(7235, LogLevel.Information, "Payables aging report generated: asOf={AsOf} rowCount={RowCount}")]
    public static partial void PayablesAgingGenerated(ILogger logger, DateOnly asOf, int rowCount);

    [LoggerMessage(7236, LogLevel.Information, "Cash summary report generated: from={From} to={To} rowCount={RowCount}")]
    public static partial void CashSummaryGenerated(ILogger logger, DateOnly from, DateOnly to, int rowCount);

    // Validation and Errors
    [LoggerMessage(7290, LogLevel.Error, "Reporting operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7291, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}