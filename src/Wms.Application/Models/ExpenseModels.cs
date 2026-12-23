using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Фильтр списка затрат. From/To включительные.</summary>
public sealed class ExpenseFilter
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public List<int> KindIds { get; set; } = new();
    public Marketplace? Marketplace { get; set; }

    /// <summary>true — только записи с площадкой не равной null; false — только без площадки.</summary>
    public bool? HasMarketplace { get; set; }

    public bool OnlyPosted { get; set; }
    public string? Search { get; set; }
    public int? SaleId { get; set; }
}

public sealed class ExpenseInput
{
    public int ExpenseKindId { get; set; }
    public DateOnly ExpenseDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public decimal Amount { get; set; }
    public decimal? VatAmount { get; set; }
    public Marketplace? Marketplace { get; set; }
    public int? SaleId { get; set; }
    public int? SaleLineId { get; set; }
    public int? ProductId { get; set; }
    public int? WarehouseId { get; set; }
    public string? DocumentNumber { get; set; }
    public string? Comment { get; set; }
    public string Currency { get; set; } = "RUB";
    public ExpenseSource Source { get; set; } = ExpenseSource.Manual;

    /// <summary>Провести сразу. Если false — сохранить черновик.</summary>
    public bool Post { get; set; } = true;

    /// <summary>Необязательный ключ идемпотентности ручной/импортной записи.</summary>
    public string? ExternalKey { get; set; }
}

public sealed class ExpenseRow
{
    public int Id { get; set; }
    public DateOnly ExpenseDate { get; set; }
    public string Period { get; set; } = string.Empty;
    public int ExpenseKindId { get; set; }
    public string KindCode { get; set; } = string.Empty;
    public string KindName { get; set; } = string.Empty;
    public bool IsVariable { get; set; }
    public Marketplace? Marketplace { get; set; }
    public decimal Amount { get; set; }
    public decimal? VatAmount { get; set; }
    public string Currency { get; set; } = "RUB";
    public ExpenseStatus Status { get; set; }
    public ExpenseSource Source { get; set; }
    public int? SaleId { get; set; }
    public int? SaleLineId { get; set; }
    public int? ProductId { get; set; }
    public string? ProductSku { get; set; }
    public string? ProductName { get; set; }
    public int? WarehouseId { get; set; }
    public string? WarehouseName { get; set; }
    public string? DocumentNumber { get; set; }
    public string? Comment { get; set; }
    public string? ExternalKey { get; set; }
    public int? ReversalOfEntryId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public bool IsReversal => ReversalOfEntryId.HasValue;
    public bool IsReversed { get; set; }
}

public sealed class ExpenseKindTotal
{
    public int ExpenseKindId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsVariable { get; set; }
    public decimal Amount { get; set; }
}

public sealed class ExpenseListResult
{
    public List<ExpenseRow> Rows { get; set; } = new();
    public decimal Total { get; set; }
    public decimal ReversalTotal { get; set; }
    public List<ExpenseKindTotal> ByKind { get; set; } = new();
}

public sealed class ExpenseSummary
{
    public decimal VariableTotal { get; set; }
    public decimal IndirectTotal { get; set; }
    public decimal ReversalTotal { get; set; }
}
