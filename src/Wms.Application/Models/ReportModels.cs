using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Ключи показателей дашборда для маршрутов детализации.</summary>
public static class DrilldownMetrics
{
    public const string Revenue = "revenue";
    public const string Cogs = "cogs";
    public const string GrossProfit = "gross-profit";
    public const string Margin = "margin";
    public const string InventoryValue = "inventory-value";
    public const string InventoryQuantity = "inventory-quantity";
    public const string WriteOff = "write-off";
    public const string Issue = "issue";
    public const string Capitalization = "capitalization";
    public const string Receipts = "receipts";
}

public sealed class DashboardData
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public int? WarehouseId { get; set; }
    public string WarehouseLabel { get; set; } = "Все склады";

    public decimal Revenue { get; set; }
    public decimal Cogs { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal MarginPercent { get; set; }

    public decimal WriteOffCost { get; set; }
    public decimal IssueCost { get; set; }
    public decimal CapitalizationAmount { get; set; }
    public decimal ReceiptAmount { get; set; }

    public decimal InventoryQuantity { get; set; }
    public decimal InventoryValue { get; set; }

    public string ChartTitle { get; set; } = "Динамика показателей";
    public string ChartSubtitle { get; set; } = string.Empty;
    public List<ChartPoint> Chart { get; set; } = new();

    public List<WarehouseStockItem> WarehouseStocks { get; set; } = new();
}

public sealed class ChartPoint
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public string Label { get; set; } = string.Empty;
    public string FullLabel { get; set; } = string.Empty;
    public decimal Revenue { get; set; }
    public decimal Cogs { get; set; }
    public decimal GrossProfit { get; set; }
}

public sealed class WarehouseStockItem
{
    public int WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
}

public sealed class DrilldownResult
{
    public string Metric { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public decimal Total { get; set; }
    public bool TotalIsPercent { get; set; }
    public string TotalNote { get; set; } = string.Empty;
    public bool ShowProfitColumns { get; set; }
    public List<DrilldownRow> Rows { get; set; } = new();
}

public sealed class DrilldownRow
{
    public DateOnly DocDate { get; set; }
    public DocumentType? DocType { get; set; }
    public int? DocumentId { get; set; }
    public string? DocumentNumber { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }
    public int? LotId { get; set; }

    public decimal? Revenue { get; set; }
    public decimal? Cost { get; set; }
    public decimal? Profit { get; set; }
    public decimal? MarginPercent { get; set; }
}

public sealed class StockRow
{
    public int WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
}

public sealed class LotRow
{
    public int LotId { get; set; }
    public int WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public decimal UnitCost { get; set; }
    public decimal InitialQuantity { get; set; }
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public DocumentType? SourceDocType { get; set; }
    public int? SourceDocId { get; set; }
    public string? SourceDocNumber { get; set; }
}

public sealed class LotDetails
{
    public LotRow Lot { get; set; } = new();
    public decimal DirectQuantity { get; set; }
    public decimal DirectAmount { get; set; }
    public decimal NetConsumedQuantity { get; set; }
    public decimal NetConsumedAmount { get; set; }
    public List<LotEventRow> Events { get; set; } = new();
}

public sealed class LotEventRow
{
    public DateOnly DocDate { get; set; }
    public DocumentType DocType { get; set; }
    public int DocumentId { get; set; }
    public string? DocumentNumber { get; set; }
    public string Operation { get; set; } = string.Empty;
    public decimal QuantityEffect { get; set; }
    public decimal AmountEffect { get; set; }
    public string? Note { get; set; }
}

public sealed class MovementListItem
{
    public int Id { get; set; }
    public DocumentType DocType { get; set; }
    public int DocumentId { get; set; }
    public string? DocumentNumber { get; set; }
    public DateOnly DocDate { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public int? LotId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool IsReversal { get; set; }
}
