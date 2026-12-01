using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Manufacturing;

/// <summary>
/// Metrics for Manufacturing module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class ManufacturingMetrics
{
    // Production Capacity
    public static readonly Counter<long> ProductionCapacityUpdated = Meters.Manufacturing.CreateCounter<long>("manufacturing.capacity.updated", description: "Number of production capacity updates");

    // Bills of Material
    public static readonly Counter<long> BillsOfMaterialCreated = Meters.Manufacturing.CreateCounter<long>("manufacturing.bom.created", description: "Number of bills of material created");
    public static readonly Counter<long> BillsOfMaterialUpdated = Meters.Manufacturing.CreateCounter<long>("manufacturing.bom.updated", description: "Number of bills of material updated");
    public static readonly Counter<long> BillsOfMaterialStateChanged = Meters.Manufacturing.CreateCounter<long>("manufacturing.bom.state_changed", description: "Number of bill of material state changes");

    // Work Orders
    public static readonly Counter<long> WorkOrdersCreated = Meters.Manufacturing.CreateCounter<long>("manufacturing.work_order.created", description: "Number of work orders created");
    public static readonly Counter<long> WorkOrdersStateChanged = Meters.Manufacturing.CreateCounter<long>("manufacturing.work_order.state_changed", description: "Number of work order state changes");
    public static readonly Counter<long> WorkOrdersMaterialsReserved = Meters.Manufacturing.CreateCounter<long>("manufacturing.work_order.materials_reserved", description: "Number of work orders with materials reserved");
    public static readonly Counter<long> WorkOrdersCompleted = Meters.Manufacturing.CreateCounter<long>("manufacturing.work_order.completed", description: "Number of work orders completed");
    public static readonly Counter<long> WorkOrdersCancelled = Meters.Manufacturing.CreateCounter<long>("manufacturing.work_order.cancelled", description: "Number of work orders cancelled");
    public static readonly Histogram<double> WorkOrderPlannedQuantity = Meters.Manufacturing.CreateHistogram<double>("manufacturing.work_order.planned_quantity", unit: "quantity", description: "Planned quantity of work orders");
    public static readonly Histogram<double> WorkOrderActualLaborHours = Meters.Manufacturing.CreateHistogram<double>("manufacturing.work_order.actual_labor_hours", unit: "hours", description: "Actual labor hours for completed work orders");
    public static readonly Histogram<double> WorkOrderTotalProductionCost = Meters.Manufacturing.CreateHistogram<double>("manufacturing.work_order.total_production_cost", unit: "currency", description: "Total production cost for completed work orders");

    // Quality Inspections
    public static readonly Counter<long> QualityInspectionsCreated = Meters.Manufacturing.CreateCounter<long>("manufacturing.quality_inspection.created", description: "Number of quality inspections created");
    public static readonly Histogram<double> QualityInspectionSampleQuantity = Meters.Manufacturing.CreateHistogram<double>("manufacturing.quality_inspection.sample_quantity", unit: "quantity", description: "Sample quantity for quality inspections");
}