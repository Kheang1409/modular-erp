using Microsoft.Extensions.Logging;

namespace Erp.Modules.Inventory;

/// <summary>
/// Structured logging for Inventory module using LoggerMessage pattern.
/// Event IDs: 5000-5099 reserved for Inventory module.
/// </summary>
internal static partial class InventoryLog
{
    // Warehouses
    [LoggerMessage(5000, LogLevel.Information, "Warehouse created: {WarehouseId}")]
    public static partial void WarehouseCreated(ILogger logger, Guid warehouseId);

    [LoggerMessage(5001, LogLevel.Information, "Warehouse updated: {WarehouseId} by {UserId}")]
    public static partial void WarehouseUpdated(ILogger logger, Guid warehouseId, Guid? userId);

    // Locations
    [LoggerMessage(5010, LogLevel.Information, "Location created: {LocationId}")]
    public static partial void LocationCreated(ILogger logger, Guid locationId);

    [LoggerMessage(5011, LogLevel.Information, "Location updated: {LocationId} by {UserId}")]
    public static partial void LocationUpdated(ILogger logger, Guid locationId, Guid? userId);

    // Stock Moves
    [LoggerMessage(5020, LogLevel.Information, "Stock move created: {MoveId} type={Type} product={ProductId} qty={Quantity}")]
    public static partial void StockMoveCreated(ILogger logger, Guid moveId, string type, Guid productId, decimal quantity);

    [LoggerMessage(5021, LogLevel.Information, "Stock move batch created: {Count} moves")]
    public static partial void StockMoveBatchCreated(ILogger logger, int count);

    [LoggerMessage(5022, LogLevel.Information, "Stock move completed: {MoveId} by {UserId}")]
    public static partial void StockMoveCompleted(ILogger logger, Guid moveId, Guid? userId);

    [LoggerMessage(5023, LogLevel.Information, "Stock move cancelled: {MoveId} by {UserId}")]
    public static partial void StockMoveCancelled(ILogger logger, Guid moveId, Guid? userId);

    [LoggerMessage(5024, LogLevel.Information, "Stock move corrected: {MoveId} -> {ReversalId} by {UserId}")]
    public static partial void StockMoveCorrected(ILogger logger, Guid moveId, Guid reversalId, Guid? userId);

    // Reservations
    [LoggerMessage(5030, LogLevel.Information, "Stock reserved: {ReservationId} product={ProductId} location={LocationId} qty={Quantity}")]
    public static partial void StockReserved(ILogger logger, Guid reservationId, Guid productId, Guid locationId, decimal quantity);

    [LoggerMessage(5031, LogLevel.Information, "Stock reservation released: {ReservationId} by {UserId}")]
    public static partial void StockReservationReleased(ILogger logger, Guid reservationId, Guid? userId);

    // Production
    [LoggerMessage(5040, LogLevel.Information, "Production materials reserved: {WorkOrderId} count={Count}")]
    public static partial void ProductionMaterialsReserved(ILogger logger, Guid workOrderId, int count);

    [LoggerMessage(5041, LogLevel.Information, "Production completed: {WorkOrderId} output={OutputProductId} qty={OutputQuantity}")]
    public static partial void ProductionCompleted(ILogger logger, Guid workOrderId, Guid outputProductId, decimal outputQuantity);
}