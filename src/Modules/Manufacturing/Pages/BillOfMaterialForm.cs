using System.ComponentModel.DataAnnotations;
using Erp.Modules.Manufacturing.Contracts;

namespace Erp.Modules.Manufacturing.Pages;

public sealed class BillOfMaterialForm
{
    public string? Number { get; set; }

    [Required]
    public Guid ProductId { get; set; } = Guid.Empty;

    [Required, StringLength(30)]
    public string? Revision { get; set; }

    [Range(typeof(decimal), "0.0001", "999999999")]
    public decimal OutputQuantity { get; set; } = 1;

    [StringLength(2000)]
    public string? Notes { get; set; }

    public string? ConcurrencyStamp { get; set; }

    public List<BillOfMaterialLineForm> Lines { get; set; } = [new()];

    public BillOfMaterialRequest ToRequest() =>
        new(Number, ProductId, Revision, OutputQuantity,
            Lines.Select(x => x.ToRequest()).ToList(), Notes, ConcurrencyStamp);

    public static BillOfMaterialForm From(BillOfMaterialResponse x) =>
        new()
        {
            Number = x.Number,
            ProductId = x.ProductId,
            Revision = x.Revision,
            OutputQuantity = x.OutputQuantity,
            Notes = x.Notes,
            ConcurrencyStamp = x.ConcurrencyStamp,
            Lines = x.Components.Select(l => new BillOfMaterialLineForm
            {
                ComponentProductId = l.ComponentProductId,
                Quantity = l.Quantity,
                UnitCode = l.UnitCode,
                Notes = l.Notes,
                StandardUnitCost = l.StandardUnitCost
            }).ToList()
        };
}

public sealed class BillOfMaterialLineForm
{
    [Required]
    public Guid ComponentProductId { get; set; } = Guid.Empty;

    [Range(typeof(decimal), "0.0001", "999999999")]
    public decimal Quantity { get; set; } = 1;

    [StringLength(20)]
    public string? UnitCode { get; set; }

    [StringLength(1000)]
    public string? Notes { get; set; }

    [Range(typeof(decimal), "0", "999999999")]
    public decimal StandardUnitCost { get; set; } = 0;

    public BillOfMaterialLineRequest ToRequest() =>
        new(ComponentProductId, Quantity, UnitCode, Notes, StandardUnitCost);
}