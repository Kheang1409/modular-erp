using Microsoft.Extensions.Logging;

namespace Erp.Modules.Sales;

/// <summary>
/// Structured logging for Sales module using LoggerMessage pattern.
/// Event IDs: 7500-7599 reserved for Sales module.
/// </summary>
internal static partial class SalesLog
{
    // Quotations
    [LoggerMessage(7500, LogLevel.Information, "Quotation created: {QuotationId} number={Number} customer={CustomerId} total={Total}")]
    public static partial void QuotationCreated(ILogger logger, Guid quotationId, string number, Guid customerId, decimal total);

    [LoggerMessage(7501, LogLevel.Information, "Quotation updated: {QuotationId} number={Number} by {UserId}")]
    public static partial void QuotationUpdated(ILogger logger, Guid quotationId, string number, Guid? userId);

    [LoggerMessage(7502, LogLevel.Information, "Quotation state changed: {QuotationId} {FromState} -> {ToState} by {UserId}")]
    public static partial void QuotationStateChanged(ILogger logger, Guid quotationId, string fromState, string toState, Guid? userId);

    [LoggerMessage(7503, LogLevel.Information, "Quotation archived: {QuotationId} by {UserId}")]
    public static partial void QuotationArchived(ILogger logger, Guid quotationId, Guid? userId);

    [LoggerMessage(7504, LogLevel.Information, "Quotation reactivated: {QuotationId} by {UserId}")]
    public static partial void QuotationReactivated(ILogger logger, Guid quotationId, Guid? userId);

    // Sales Orders
    [LoggerMessage(7510, LogLevel.Information, "Sales order created: {SalesOrderId} number={Number} fromQuotation={QuotationId} customer={CustomerId} total={Total}")]
    public static partial void SalesOrderCreated(ILogger logger, Guid salesOrderId, string number, Guid quotationId, Guid customerId, decimal total);

    [LoggerMessage(7511, LogLevel.Information, "Sales order state changed: {SalesOrderId} {FromState} -> {ToState} by {UserId}")]
    public static partial void SalesOrderStateChanged(ILogger logger, Guid salesOrderId, string fromState, string toState, Guid? userId);

    // Search
    [LoggerMessage(7520, LogLevel.Information, "Quotations search executed: page={Page} pageSize={PageSize} total={Total}")]
    public static partial void QuotationsSearchExecuted(ILogger logger, int page, int pageSize, int total);

    [LoggerMessage(7521, LogLevel.Information, "Sales orders search executed: page={Page} pageSize={PageSize} total={Total}")]
    public static partial void SalesOrdersSearchExecuted(ILogger logger, int page, int pageSize, int total);

    // Validation and Errors
    [LoggerMessage(7590, LogLevel.Error, "Sales operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7591, LogLevel.Error, "Concurrency conflict in {EntityType} {EntityId}")]
    public static partial void ConcurrencyConflict(ILogger logger, string entityType, Guid entityId);

    [LoggerMessage(7592, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}