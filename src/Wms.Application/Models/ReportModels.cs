using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Ключи показателей дашборда для маршрутов детализации.</summary>
public static class DrilldownMetrics
{
    public const string Revenue = "revenue";
    public const string Cogs = "cogs";
    public const string GrossProfit = "gross-profit";
    public const string Margin = "margin";
    public const string VariableExpenses = "variable-expenses";
    public const string ContributionProfit = "contribution-profit";
    public const string IndirectExpenses = "indirect-expenses";
    public const string NetProfit = "net-profit";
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

    /// <summary>Выбранные площадки (null-элемент — «Без площадки»). Пусто — все.</summary>
    public List<Marketplace?> Marketplaces { get; set; } = new();

    public decimal Revenue { get; set; }
    public decimal Cogs { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal MarginPercent { get; set; }
    public decimal? GrossMarginPercent { get; set; }

    /// <summary>Переменные затраты (ExpenseKind.IsVariable = true).</summary>
    public decimal VariableExpenses { get; set; }
    public decimal ContributionProfit { get; set; }
    public decimal? ContributionMarginPercent { get; set; }

    /// <summary>Косвенные затраты (ExpenseKind.IsVariable = false).</summary>
    public decimal IndirectExpenses { get; set; }
    public decimal NetProfit { get; set; }
    public decimal? NetMarginPercent { get; set; }

    /// <summary>Косвенные затраты без привязки к площадке (не распределяются по площадкам).</summary>
    public decimal UnallocatedIndirectExpenses { get; set; }

    public List<MarketplaceBreakdownRow> MarketplaceBreakdown { get; set; } = new();

    public decimal WriteOffCost { get; set; }
    public decimal IssueCost { get; set; }
    public decimal CapitalizationAmount { get; set; }
    public decimal ReceiptAmount { get; set; }

    public decimal InventoryQuantity { get; set; }
    public decimal InventoryValue { get; set; }

    /// <summary>Количество запасов в разбивке по единицам измерения (ОКЕИ). Разные единицы не суммируются.</summary>
    public List<QuantityByUnit> InventoryQuantityByUnit { get; set; } = new();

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
    public decimal ContributionProfit { get; set; }
    public decimal NetProfit { get; set; }
}

public sealed class WarehouseStockItem
{
    public int WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public List<QuantityByUnit> QuantityByUnit { get; set; } = new();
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

    /// <summary>Маржа итога (валовая/маржинальная/чистая) для шапки и итоговой строки; null при нулевой выручке.</summary>
    public decimal? TotalMarginPercent { get; set; }

    public List<DrilldownRow> Rows { get; set; } = new();

    /// <summary>Для количественных показателей — итог в разбивке по ОКЕИ.</summary>
    public List<QuantityByUnit> QuantityByUnit { get; set; } = new();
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
    public int UnitId { get; set; }
    public string UnitOkeiCode { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }
    public int? LotId { get; set; }

    /// <summary>Ссылка на запись затраты для детализации.</summary>
    public int? ExpenseEntryId { get; set; }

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
    public int UnitId { get; set; }
    public string UnitOkeiCode { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Количество в одной единице измерения по ОКЕИ.</summary>
public sealed class QuantityByUnit
{
    public int UnitId { get; set; }
    public string OkeiCode { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
}

public sealed class LotRow
{
    public int LotId { get; set; }

    /// <summary>Сквозной номер партии по возрастанию даты документа (не внутренний Id).</summary>
    public int LotNumber { get; set; }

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
    public int UnitId { get; set; }
    public string UnitOkeiCode { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public int? LotId { get; set; }
    public int? LotNumber { get; set; }
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool IsReversal { get; set; }

    /// <summary>Выручка строки реализации (для движений типа Sale).</summary>
    public decimal? Revenue { get; set; }

    /// <summary>Исходное движение, которое сторнирует это движение (только для сторно-строк).</summary>
    public int? ReversalOfMovementId { get; set; }

    /// <summary>Сторно-движение, которое сторнировало это движение (для исходных строк).</summary>
    public int? ReversedByMovementId { get; set; }

    /// <summary>true — это движение уже сторнировано обратным движением.</summary>
    public bool IsReversed { get; set; }

    /// <summary>Фактические партии списания (LotConsumption) для расходных движений.</summary>
    public List<MovementLotAllocation> Allocations { get; set; } = new();
}

/// <summary>Доля партии в расходном (или сторнирующем) движении для регистра.</summary>
public sealed class MovementLotAllocation
{
    public int LotId { get; set; }
    public int LotNumber { get; set; }
    public DateOnly LotDocDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Amount { get; set; }
    public bool IsReversal { get; set; }
}

/// <summary>
/// Итоги регистра движений. Сторно-пары (исходное и обратное движения) исключены из оборотов
/// прихода/расхода и показаны отдельно; сальдо при этом не меняется.
/// </summary>
public sealed class MovementSummary
{
    public decimal InflowAmount { get; init; }
    public decimal OutflowAmount { get; init; }
    public decimal ReversalInflowAmount { get; init; }
    public decimal ReversalOutflowAmount { get; init; }

    /// <summary>Сальдо по всем строкам регистра (сумма Amount движений).</summary>
    public decimal BalanceAmount =>
        InflowAmount + OutflowAmount + ReversalInflowAmount + ReversalOutflowAmount;

    /// <summary>Сумма строк итогов должна совпадать с суммой движений регистра.</summary>
    public decimal TotalOfSummaryRows => BalanceAmount;

    public List<QuantityByUnit> QuantityByUnit { get; init; } = new();
}

/// <summary>Товар, отсортированный по выручке или прибыли за период (для панели «Топ товаров»).</summary>
public sealed class TopProductRow
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public decimal Cost { get; set; }
    public decimal Profit { get; set; }
    public decimal? MarginPercent { get; set; }
}

/// <summary>Строка разреза прибыли по маркетплейсу.</summary>
public sealed class MarketplaceBreakdownRow
{
    public Marketplace? Marketplace { get; set; }
    public string Label { get; set; } = string.Empty;
    public bool IsUnallocatedRow => Marketplace is null;
    public decimal Revenue { get; set; }
    public decimal Cogs { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal? GrossMarginPercent { get; set; }
    public decimal VariableExpenses { get; set; }
    public decimal ContributionProfit { get; set; }
    public decimal? ContributionMarginPercent { get; set; }
    public decimal IndirectExpenses { get; set; }

    /// <summary>Косвенные затраты без привязки к площадке; не распределяются на площадки.</summary>
    public decimal UnallocatedIndirectExpenses { get; set; }

    public decimal NetProfit { get; set; }
    public decimal? NetMarginPercent { get; set; }
}

public sealed class MarketplaceBreakdown
{
    public List<MarketplaceBreakdownRow> Rows { get; set; } = new();
    public MarketplaceBreakdownRow Total { get; set; } = new();
}

public enum ProductProfitabilitySort
{
    ProfitAfterDirectDesc = 0,
    RevenueDesc = 1,
    GrossProfitDesc = 2,
    MarginDesc = 3
}

public sealed class ProductProfitabilityQuery
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public int? WarehouseId { get; set; }
    public List<Marketplace?> Marketplaces { get; set; } = new();
    public string? Text { get; set; }
    public bool IncludeInactive { get; set; } = true;
    public ProductProfitabilitySort Sort { get; set; } = ProductProfitabilitySort.ProfitAfterDirectDesc;
    public int Skip { get; set; }
    public int Take { get; set; } = 50;
}

public sealed class ProductProfitabilityRow
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UnitId { get; set; }
    public string UnitShortName { get; set; } = string.Empty;
    public decimal QuantitySold { get; set; }
    public decimal Revenue { get; set; }
    public decimal Cost { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal? GrossMarginPercent { get; set; }
    public decimal DirectExpenses { get; set; }
    public decimal ProfitAfterDirect { get; set; }
    public decimal AllocatedIndirect { get; set; }
    public decimal ProfitWithAllocated { get; set; }
    public decimal? ProfitWithAllocatedMarginPercent { get; set; }
    public bool IsNegativeMargin { get; set; }
    public bool HasAllocatedIndirect => AllocatedIndirect != 0m;
}

public sealed class ProductProfitabilityResult
{
    public List<ProductProfitabilityRow> Rows { get; set; } = new();
    public int TotalCount { get; set; }
    public bool HasMore { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal TotalCost { get; set; }
    public decimal TotalGrossProfit { get; set; }
    public decimal TotalDirectExpenses { get; set; }
    public decimal TotalProfitAfterDirect { get; set; }
    public decimal TotalIndirectExpenses { get; set; }
    public decimal TotalAllocatedIndirect { get; set; }
    public decimal TotalProfitWithAllocated { get; set; }

    /// <summary>Переменные затраты без привязки к товару/продаже — отдельной строкой, чтобы итоги сходились.</summary>
    public decimal UnallocatedVariableExpenses { get; set; }

    /// <summary>Косвенные затраты, которые не удалось распределить (например, при нулевой выручке).</summary>
    public decimal UnallocatedIndirectExpenses { get; set; }

    /// <summary>Итог прибыли периода после всех затрат; совпадает с чистой прибылью дашборда.</summary>
    public decimal TotalProfitAfterAllExpenses { get; set; }
}
