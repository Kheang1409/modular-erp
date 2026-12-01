using Microsoft.Extensions.Logging;

namespace Erp.Modules.Manufacturing;

/// <summary>
/// Structured logging for Manufacturing module using LoggerMessage pattern.
/// Event IDs: 7000-7099 reserved for Manufacturing module.
/// </summary>
internal static partial class ManufacturingLog
{
    // Production Capacity
    [LoggerMessage(7000, LogLevel.Information, "Production capacity updated: {HoursPerDay} hours/day by {UserId}")]
    public static partial void ProductionCapacityUpdated(ILogger logger, decimal hoursPerDay, Guid? userId);

    // Bills of Material
    [LoggerMessage(7010, LogLevel.Information, "Bill of material created: {BomId} number={Number} product={ProductId}")]
    public static partial void BillOfMaterialCreated(ILogger logger, Guid bomId, string number, Guid productId);

    [LoggerMessage(7011, LogLevel.Information, "Bill of material updated: {BomId} by {UserId}")]
    public static partial void BillOfMaterialUpdated(ILogger logger, Guid bomId, Guid? userId);

    [LoggerMessage(7012, LogLevel.Information, "Bill of material state changed: {BomId} {FromState} -> {ToState} by {UserId}")]
    public static partial void BillOfMaterialStateChanged(ILogger logger, Guid bomId, string fromState, string toState, Guid? userId);

    // Work Orders
    [LoggerMessage(7020, LogLevel.Information, "Work order created: {WorkOrderId} number={Number} bom={BillOfMaterialId} qty={PlannedQuantity}")]
    public static partial void WorkOrderCreated(ILogger logger, Guid workOrderId, string number, Guid billOfMaterialId, decimal plannedQuantity);

    [LoggerMessage(7021, LogLevel.Information, "Work order state changed: {WorkOrderId} {FromState} -> {ToState} by {UserId}")]
    public static partial void WorkOrderStateChanged(ILogger logger, Guid workOrderId, string fromState, string toState, Guid? userId);

    [LoggerMessage(7022, LogLevel.Information, "Work order materials reserved: {WorkOrderId} materialCount={MaterialCount}")]
    public static partial void WorkOrderMaterialsReserved(ILogger logger, Guid workOrderId, int materialCount);

    [LoggerMessage(7023, LogLevel.Information, "Work order production completed: {WorkOrderId} output={OutputQuantity} actualLaborHours={ActualLaborHours}")]
    public static partial void WorkOrderCompleted(ILogger logger, Guid workOrderId, decimal outputQuantity, decimal actualLaborHours);

    [LoggerMessage(7024, LogLevel.Warning, "Work order capacity check failed: {WorkOrderId} - {Reason}")]
    public static partial void WorkOrderCapacityCheckFailed(ILogger logger, Guid workOrderId, string reason);

    [LoggerMessage(7025, LogLevel.Warning, "Work order material reservation failed: {WorkOrderId} - {Reason}")]
    public static partial void WorkOrderMaterialReservationFailed(ILogger logger, Guid workOrderId, string reason);

    // Quality Inspections
    [LoggerMessage(7030, LogLevel.Information, "Quality inspection created: {InspectionId} workOrder={WorkOrderId} decision={Decision} sampleQty={SampleQuantity}")]
    public static partial void QualityInspectionCreated(ILogger logger, Guid inspectionId, Guid workOrderId, string decision, decimal sampleQuantity);

    // Validation and Errors
    [LoggerMessage(7090, LogLevel.Error, "Manufacturing operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7091, LogLevel.Error, "Concurrency conflict in {EntityType} {EntityId}")]
    public static partial void ConcurrencyConflict(ILogger logger, string entityType, Guid entityId);

    [LoggerMessage(7092, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}