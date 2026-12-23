using Wms.Domain.Enums;

namespace Wms.Application.Models;

/// <summary>Строка документа на входе сервиса сохранения черновика.</summary>
public sealed class DocumentLineInput
{
    public int ProductId { get; set; }
    public decimal Quantity { get; set; } = 1m;
    public decimal Price { get; set; }
    public decimal ConversionFactor { get; set; } = 1m;
    public int? LotId { get; set; }
    public Marketplace? Marketplace { get; set; }
    public string? ExternalOrderId { get; set; }
    public bool ReturnToOriginalLot { get; set; }
}

/// <summary>Шапка и строки документа на входе сервиса сохранения черновика.</summary>
public sealed class DocumentInput
{
    public string? Number { get; set; }
    public DateOnly DocDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public int WarehouseId { get; set; }
    public string? Comment { get; set; }
    public WriteOffReason? WriteOffReason { get; set; }
    public List<DocumentLineInput> Lines { get; set; } = new();
}

public sealed class DocumentSummary
{
    public int Id { get; set; }
    public DocumentType DocType { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateOnly DocDate { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public DocumentStatus Status { get; set; }
    public bool IsReversed { get; set; }
    public decimal TotalAmount { get; set; }
    public int LinesCount { get; set; }
    public string? Comment { get; set; }
    public string? Extra { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class DocumentDetails
{
    public int Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public DocumentType DocType { get; set; }
    public DateOnly DocDate { get; set; }
    public int WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public DocumentStatus Status { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public WriteOffReason? WriteOffReason { get; set; }
    public decimal TotalAmount { get; set; }
    public List<DocumentLineView> Lines { get; set; } = new();
    public List<DocumentMovementView> Movements { get; set; } = new();

    public bool IsReversed => ReversedAt.HasValue;
}

public sealed class DocumentLineView
{
    public int LineNo { get; set; }
    public int LineId { get; set; }
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal ConversionFactor { get; set; }
    public decimal Price { get; set; }
    public decimal Amount { get; set; }
    public int? LotId { get; set; }
    public DateOnly? LotDocDate { get; set; }
    public decimal? LotUnitCost { get; set; }
    public Marketplace? Marketplace { get; set; }
    public string? ExternalOrderId { get; set; }
    public bool ReturnToOriginalLot { get; set; }
    public List<AllocationView> Allocations { get; set; } = new();
}

/// <summary>Детализация списания строки по партиям (LotConsumption).</summary>
public sealed class AllocationView
{
    public int MovementId { get; set; }
    public int LotId { get; set; }
    public DateOnly LotDocDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Amount { get; set; }

    /// <summary>true — строка относится к сторнирующему движению (восстановление в партию).</summary>
    public bool IsReversal { get; set; }
}

public sealed class DocumentMovementView
{
    public int Id { get; set; }
    public int DocLineId { get; set; }
    public DateOnly DocDate { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string UnitShortName { get; set; } = string.Empty;
    public int? LotId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public int? ReversalOfMovementId { get; set; }
    public bool IsReversal => ReversalOfMovementId.HasValue;
}
