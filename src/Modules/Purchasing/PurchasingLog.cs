using Microsoft.Extensions.Logging;

namespace Erp.Modules.Purchasing;

/// <summary>
/// Structured logging for Purchasing module using LoggerMessage pattern.
/// Event IDs: 7600-7699 reserved for Purchasing module.
/// </summary>
internal static partial class PurchasingLog
{
    // Purchase Orders
    [LoggerMessage(7600, LogLevel.Information, "Purchase order created: {PurchaseOrderId} number={Number} supplier={SupplierId} total={Total}")]
    public static partial void PurchaseOrderCreated(ILogger logger, Guid purchaseOrderId, string number, Guid supplierId, decimal total);

    [LoggerMessage(7601, LogLevel.Information, "Purchase order updated: {PurchaseOrderId} number={Number} by {UserId}")]
    public static partial void PurchaseOrderUpdated(ILogger logger, Guid purchaseOrderId, string number, Guid? userId);

    [LoggerMessage(7602, LogLevel.Information, "Purchase order state changed: {PurchaseOrderId} {FromState} -> {ToState} by {UserId}")]
    public static partial void PurchaseOrderStateChanged(ILogger logger, Guid purchaseOrderId, string fromState, string toState, Guid? userId);

    [LoggerMessage(7603, LogLevel.Information, "Purchase order archived: {PurchaseOrderId} by {UserId}")]
    public static partial void PurchaseOrderArchived(ILogger logger, Guid purchaseOrderId, Guid? userId);

    [LoggerMessage(7604, LogLevel.Information, "Purchase order reactivated: {PurchaseOrderId} by {UserId}")]
    public static partial void PurchaseOrderReactivated(ILogger logger, Guid purchaseOrderId, Guid? userId);

    // Supplier Contracts
    [LoggerMessage(7610, LogLevel.Information, "Supplier contract created: {ContractId} supplier={SupplierId} number={ContractNumber}")]
    public static partial void SupplierContractCreated(ILogger logger, Guid contractId, Guid supplierId, string contractNumber);

    [LoggerMessage(7611, LogLevel.Information, "Supplier contract state changed: {ContractId} {FromState} -> {ToState} by {UserId}")]
    public static partial void SupplierContractStateChanged(ILogger logger, Guid contractId, string fromState, string toState, Guid? userId);

    // Supplier Evaluations
    [LoggerMessage(7620, LogLevel.Information, "Supplier evaluation created: {EvaluationId} supplier={SupplierId} quality={QualityScore} delivery={DeliveryScore} responsiveness={ResponsivenessScore}")]
    public static partial void SupplierEvaluationCreated(ILogger logger, Guid evaluationId, Guid supplierId, int qualityScore, int deliveryScore, int responsivenessScore);

    // Search
    [LoggerMessage(7630, LogLevel.Information, "Purchase orders search executed: page={Page} pageSize={PageSize} total={Total}")]
    public static partial void PurchaseOrdersSearchExecuted(ILogger logger, int page, int pageSize, int total);

    // Validation and Errors
    [LoggerMessage(7690, LogLevel.Error, "Purchasing operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7691, LogLevel.Error, "Concurrency conflict in {EntityType} {EntityId}")]
    public static partial void ConcurrencyConflict(ILogger logger, string entityType, Guid entityId);

    [LoggerMessage(7692, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}