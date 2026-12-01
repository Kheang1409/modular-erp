using System.ComponentModel.DataAnnotations;
using Erp.Modules.Manufacturing.Contracts;

namespace Erp.Modules.Manufacturing.Pages;

public sealed class WorkOrderForm
{
    public string? Number { get; set; }

    [Required]
    public Guid BillOfMaterialId { get; set; } = Guid.Empty;

    [Range(typeof(decimal), "0.0001", "999999999")]
    public decimal PlannedQuantity { get; set; } = 1;

    public DateOnly? PlannedStartDate { get; set; }

    public DateOnly? PlannedEndDate { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    [Required]
    public Guid InventoryLocationId { get; set; } = Guid.Empty;

    [Range(typeof(decimal), "0.01", "999999999")]
    public decimal PlannedLaborHours { get; set; } = 8;

    [Required, StringLength(3, MinimumLength = 3)]
    public string CostCurrencyCode { get; set; } = "USD";

    public string? ConcurrencyStamp { get; set; }

    public CreateWorkOrderRequest ToRequest() =>
        new(Number, BillOfMaterialId, PlannedQuantity, PlannedStartDate, PlannedEndDate, Notes, InventoryLocationId, PlannedLaborHours, CostCurrencyCode);

    public static WorkOrderForm From(WorkOrderResponse x) =>
        new()
        {
            Number = x.Number,
            BillOfMaterialId = x.BillOfMaterialId,
            PlannedQuantity = x.PlannedQuantity,
            PlannedStartDate = x.PlannedStartDate,
            PlannedEndDate = x.PlannedEndDate,
            Notes = x.Notes,
            InventoryLocationId = x.InventoryLocationId ?? Guid.Empty,
            PlannedLaborHours = x.PlannedLaborHours,
            CostCurrencyCode = x.CostCurrencyCode ?? "USD",
            ConcurrencyStamp = x.ConcurrencyStamp
        };
}