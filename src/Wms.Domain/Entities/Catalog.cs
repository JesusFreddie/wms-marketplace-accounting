using Wms.Domain.Enums;

namespace Wms.Domain.Entities;

/// <summary>Тип единицы измерения по ОКЕИ.</summary>
public class Unit
{
    public int Id { get; set; }
    public string OkeiCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public bool AllowsFractional { get; set; }
}

/// <summary>Склад.</summary>
public class Warehouse
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public WarehouseKind Kind { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Товар (номенклатура).</summary>
public class Product
{
    public int Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UnitId { get; set; }
    public decimal VatRate { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Штрихкод (необязателен), участвует в поиске и ранжировании.</summary>
    public string? Barcode { get; set; }

    /// <summary>
    /// Денормализованный текст для поиска: SKU, наименование, штрихкод и внешние SKU площадок
    /// в нижнем регистре, разделители приведены к пробелам.
    /// </summary>
    public string SearchText { get; set; } = string.Empty;

    public Unit? Unit { get; set; }
}

/// <summary>Соответствие товара внешнему артикулу маркетплейса.</summary>
public class MarketplaceSku
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Marketplace Marketplace { get; set; }
    public string ExternalSku { get; set; } = string.Empty;

    public Product? Product { get; set; }
}
