using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Inventory;

/// <summary>
/// Metrics for Inventory module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class InventoryMetrics
{
    // Warehouses
    public static readonly Counter<long> WarehousesCreated = Meters.Inventory.CreateCounter<long>("inventory.warehouses.created", description: "Number of warehouses created");
    public static readonly Counter<long> WarehousesUpdated = Meters.Inventory.CreateCounter<long>("inventory.warehouses.updated", description: "Number of warehouses updated");

    // Locations
    public static readonly Counter<long> LocationsCreated = Meters.Inventory.CreateCounter<long>("inventory.locations.created", description: "Number of locations created");
    public static readonly Counter<long> LocationsUpdated = Meters.Inventory.CreateCounter<long>("inventory.locations.updated", description: "Number of locations updated");

    // Stock Moves
    public static readonly Counter<long> StockMovesCreated = Meters.Inventory.CreateCounter<long>("inventory.moves.created", description: "Number of stock moves created");
    public static readonly Counter<long> StockMovesCompleted = Meters.Inventory.CreateCounter<long>("inventory.moves.completed", description: "Number of stock moves completed");
    public static readonly Counter<long> StockMovesCancelled = Meters.Inventory.CreateCounter<long>("inventory.moves.cancelled", description: "Number of stock moves cancelled");
    public static readonly Counter<long> StockMovesCorrected = Meters.Inventory.CreateCounter<long>("inventory.moves.corrected", description: "Number of stock moves corrected (reversed)");
    public static readonly Histogram<double> StockMoveQuantity = Meters.Inventory.CreateHistogram<double>("inventory.move.quantity", unit: "quantity", description: "Quantity of stock moves");

    // Reservations
    public static readonly Counter<long> StockReserved = Meters.Inventory.CreateCounter<long>("inventory.reserved", description: "Number of stock reservations created");
    public static readonly Counter<long> StockReservationsReleased = Meters.Inventory.CreateCounter<long>("inventory.reservations.released", description: "Number of stock reservations released");
    public static readonly Histogram<double> ReservationQuantity = Meters.Inventory.CreateHistogram<double>("inventory.reservation.quantity", unit: "quantity", description: "Quantity of stock reservations");

    // Production
    public static readonly Counter<long> ProductionMaterialsReserved = Meters.Inventory.CreateCounter<long>("inventory.production.materials_reserved", description: "Number of production material reservations");
    public static readonly Counter<long> ProductionCompleted = Meters.Inventory.CreateCounter<long>("inventory.production.completed", description: "Number of production completions");
    public static readonly Histogram<double> ProductionOutputQuantity = Meters.Inventory.CreateHistogram<double>("inventory.production.output_quantity", unit: "quantity", description: "Output quantity of production completions");
}