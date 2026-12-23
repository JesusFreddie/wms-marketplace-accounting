using Wms.Domain.Enums;

namespace Wms.Application.Models;

public sealed class UnitInput
{
    public int? Id { get; set; }
    public string OkeiCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public bool AllowsFractional { get; set; }
}

public sealed class WarehouseInput
{
    public int? Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public WarehouseKind Kind { get; set; } = WarehouseKind.Own;
    public bool IsActive { get; set; } = true;
}

public sealed class ProductInput
{
    public int? Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UnitId { get; set; }
    public decimal VatRate { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Barcode { get; set; }
}

public sealed class MarketplaceSkuInput
{
    public int? Id { get; set; }
    public int ProductId { get; set; }
    public Marketplace Marketplace { get; set; } = Marketplace.Ozon;
    public string ExternalSku { get; set; } = string.Empty;
}
